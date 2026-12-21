using Microsoft.Extensions.Logging;

namespace GraphMailer.Service.Services;

/// <summary>
/// Mailboxes Exchange Online is currently throttling or cannot serve (Graph user key → hold).
/// One such attempt holds back every queued message through that mailbox until the failed
/// message's own next retry: the condition is per mailbox, so the others would fail the same
/// way, add load to a mailbox that may already be saturated, and keep a delivery worker busy
/// for nothing. In-memory only: after a restart the first attempt simply re-learns it.
/// Thread-safe, because the delivery workers of <see cref="QueueProcessor"/> run in parallel.
/// </summary>
internal sealed class MailboxHolds(ILogger logger)
{
    // A hold that keeps being renewed for this long is no longer a blip: from here on the operator
    // gets one Warning pointing at the usual causes (other clients loading the mailbox, an
    // Exchange Online incident). Shorter holds stay a single first-hold warning.
    internal static readonly TimeSpan PersistentHoldThreshold = TimeSpan.FromMinutes(15);

    /// <param name="Until">Hold ends (UTC): the failed message's next retry.</param>
    /// <param name="Since">First failure of this uninterrupted hold (UTC).</param>
    /// <param name="PersistenceReported">The persistent-hold warning has been logged.</param>
    internal readonly record struct MailboxHold(DateTime Until, DateTime Since, bool PersistenceReported);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, MailboxHold> _holds = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger _logger = logger;

    /// <summary>True while <paramref name="mailbox"/> is held back after a throttled attempt.</summary>
    internal bool IsHeld(string mailbox, out DateTime heldUntil)
    {
        MailboxHold hold;
        lock (_lock)
        {
            if (!_holds.TryGetValue(mailbox, out hold))
            {
                heldUntil = default;
                return false;
            }
        }

        // Hold elapsed: the next message goes out as a probe. The entry stays until a delivery
        // succeeds, so the recovery is logged once and a failed probe renews the hold quietly.
        heldUntil = hold.Until;
        return heldUntil > DateTime.UtcNow;
    }

    /// <summary>Lifts the hold on <paramref name="mailbox"/> after a delivery went through; returns the ended hold.</summary>
    internal MailboxHold? End(string mailbox)
    {
        lock (_lock)
            return _holds.Remove(mailbox, out var hold) ? hold : null;
    }

    /// <summary>The earliest end of a mailbox hold after <paramref name="nowUtc"/>, if any.</summary>
    internal DateTime? NextEnd(DateTime nowUtc)
    {
        lock (_lock)
        {
            DateTime? earliest = null;
            foreach (var hold in _holds.Values)
            {
                if (hold.Until > nowUtc && (earliest is null || hold.Until < earliest))
                    earliest = hold.Until;
            }
            return earliest;
        }
    }

    /// <summary>
    /// Holds back all messages through <paramref name="mailbox"/> until <paramref name="until"/>.
    /// The first hold is the operator's signal that the problem is the mailbox, not GraphMailer or
    /// the message — hence a Warning with the error code, worded by what Exchange reported: rate
    /// limiting, or a mailbox that is briefly unavailable (which says nothing about load). Renewals
    /// after a failed probe are Debug — the failed attempt itself is already logged — until the
    /// hold has lasted <see cref="PersistentHoldThreshold"/>; that gets one Warning naming the
    /// usual causes.
    /// </summary>
    internal void Hold(string mailbox, GraphDeliveryException failure, DateTime until, DateTime nowUtc)
    {
        lock (_lock) HoldLocked(mailbox, failure, until, nowUtc);
    }

    private void HoldLocked(string mailbox, GraphDeliveryException failure, DateTime until, DateTime nowUtc)
    {
        if (!_holds.TryGetValue(mailbox, out var hold))
        {
            _holds[mailbox] = new MailboxHold(until, nowUtc, PersistenceReported: false);
            if (failure.IsRateLimited)
                _logger.LogWarning(
                    "[QueueProcessor] Mailbox {Mailbox} is throttled by Exchange Online ({ErrorCode}) — holding all its queued messages until {Until:yyyy-MM-dd HH:mm:ss zzz}; other senders are not affected",
                    mailbox, failure.ErrorCode, QueueProcessor.ToLocal(until));
            else
                _logger.LogWarning(
                    "[QueueProcessor] Mailbox {Mailbox} is temporarily unavailable in Exchange Online ({ErrorCode}) — holding all its queued messages until {Until:yyyy-MM-dd HH:mm:ss zzz}; other senders are not affected",
                    mailbox, failure.ErrorCode, QueueProcessor.ToLocal(until));
            return;
        }

        var persistent = !hold.PersistenceReported && nowUtc - hold.Since >= PersistentHoldThreshold;
        _holds[mailbox] = hold with { Until = until, PersistenceReported = hold.PersistenceReported || persistent };

        if (persistent)
            _logger.LogWarning(
                "[QueueProcessor] Mailbox {Mailbox} has not accepted mail for {HeldFor} ({ErrorCode}) — holding its messages until {Until:yyyy-MM-dd HH:mm:ss zzz}. " +
                "Usual causes: other clients or apps loading this mailbox, or an Exchange Online incident (check Service health)",
                mailbox, QueueProcessor.FormatDelay(nowUtc - hold.Since), failure.ErrorCode, QueueProcessor.ToLocal(until));
        else
            _logger.LogDebug(
                "[QueueProcessor] Mailbox {Mailbox} still not accepting mail ({ErrorCode}) — holding its messages until {Until:yyyy-MM-dd HH:mm:ss zzz}",
                mailbox, failure.ErrorCode, QueueProcessor.ToLocal(until));
    }
}
