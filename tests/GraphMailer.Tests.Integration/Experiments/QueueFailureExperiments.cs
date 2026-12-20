// THROWAWAY robustness experiments (analysis thread) — not meant for main.
using System.Text.Json;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit.Abstractions;

namespace GraphMailer.Tests.Integration.Experiments;

public sealed class QueueFailureExperiments : IDisposable
{
    // tmpfs of 256 KB mounted by the experimenter: mount -t tmpfs -o size=256k tmpfs /tmp/fullfs
    private const string SmallDisk = "/tmp/fullfs";
    private readonly ITestOutputHelper _out;
    private readonly string _dir;

    public QueueFailureExperiments(ITestOutputHelper output)
    {
        _out = output;
        _dir = Path.Combine(Directory.Exists(SmallDisk) ? SmallDisk : Path.GetTempPath(), "q" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static IOptionsMonitor<T> Monitor<T>(T v) { var m = Substitute.For<IOptionsMonitor<T>>(); m.CurrentValue.Returns(v); return m; }

    private QueueProcessor Create(IGraphApiClient client, IMetricsService? metrics = null, IAdminNotificationService? notify = null)
    {
        var opts = new MailQueueOptions { MailDir = _dir, MessageExpirationHours = 24 };
        var router = Substitute.For<ISenderRouter>();
        router.Resolve(Arg.Any<string>()).Returns(ci => new SenderRoute(ci.Arg<string>(), false, null, false, "x"));
        return new QueueProcessor(Monitor(opts),
            Monitor(new GraphApiOptions { TenantId = "t", ClientId = "c", ClientSecret = "s" }),
            client, router, metrics ?? Substitute.For<IMetricsService>(), notify ?? Substitute.For<IAdminNotificationService>(),
            new BlockedMessageRecorder(Monitor(opts), Monitor(new MalwareScanOptions()), Monitor(new MessageRulesOptions()),
                NullLogger<BlockedMessageRecorder>.Instance),
            NullLogger<QueueProcessor>.Instance);
    }

    private string Enqueue(string id)
    {
        var q = Path.Combine(_dir, "queue");
        Directory.CreateDirectory(q);
        var meta = new MailMetadata { MessageId = id, From = "a@x.test", To = ["b@y.test"], ReceivedAt = DateTime.UtcNow };
        File.WriteAllText(Path.Combine(q, id + ".meta.json"), JsonSerializer.Serialize(meta, MailMetadataJsonContext.Default.MailMetadata));
        File.WriteAllText(Path.Combine(q, id + ".eml"), "Subject: t\r\n\r\nhi");
        return Path.Combine(q, id + ".meta.json");
    }

    private string Filler => Path.Combine(SmallDisk, "filler.bin");
    private void FillDisk()
    {
        try { using var fs = File.OpenWrite(Filler); var buf = new byte[4096]; while (true) fs.Write(buf); }
        catch (IOException) { }
    }
    private void FreeDisk() { if (File.Exists(Filler)) File.Delete(Filler); }

    private static IGraphApiClient Client(Func<Task<GraphDeliveryResult>> onSend)
    {
        var c = Substitute.For<IGraphApiClient>();
        c.SendAsync(default!, default!, default!, default!, default, default, default, default)
         .ReturnsForAnyArgs(_ => onSend());
        return c;
    }

    [Fact]
    public async Task E1_DiskFullAfterAcceptedSend_ResendsOnNextPass()
    {
        Skip.IfNot(Directory.Exists(SmallDisk));
        var sends = 0;
        var qp = Create(Client(() => { sends++; if (sends == 1) FillDisk(); return Task.FromResult(new GraphDeliveryResult("sendMail", 0, 0)); }));
        Enqueue("aaaa0001");
        await qp.ProcessBatchAsync();
        FreeDisk();
        await qp.ProcessBatchAsync();
        _out.WriteLine($"Graph sends for ONE queued message: {sends}");
        Assert.Equal(2, sends); // documents the duplicate
    }

    [Fact]
    public async Task E1b_MetaLockedAfterAcceptedSend_ResendsOnNextPass()
    {
        // Same with a sharing violation instead of a full disk (AV scanner / backup holding the meta):
        // simulated by turning the meta path into a non-replaceable target for one pass.
        var sends = 0;
        string? metaPath = null;
        string? saved = null;
        var qp = Create(Client(() =>
        {
            sends++;
            if (sends == 1)
            {
                saved = File.ReadAllText(metaPath!);
                File.Delete(metaPath!);
                Directory.CreateDirectory(metaPath!); // File.Move(temp, meta, overwrite) now fails
            }
            return Task.FromResult(new GraphDeliveryResult("sendMail", 0, 0));
        }));
        metaPath = Enqueue("aaaa0002");
        await qp.ProcessBatchAsync();
        Directory.Delete(metaPath, true);       // "lock" released: the old meta is back
        File.WriteAllText(metaPath, saved!);
        await qp.ProcessBatchAsync();
        _out.WriteLine($"Graph sends for ONE queued message: {sends}");
        Assert.Equal(2, sends);
    }

    [Fact]
    public async Task E4_DiskFullAfterFailedSend_BackoffIsLostAndRetriedEveryTick()
    {
        Skip.IfNot(Directory.Exists(SmallDisk));
        var sends = 0;
        var qp = Create(Client(() =>
        {
            sends++;
            FillDisk();
            throw new GraphDeliveryException("HTTP 429 TooManyRequests", false, isThrottled: true, isRateLimited: true, retryAfter: TimeSpan.FromMinutes(5));
        }));
        var meta = Enqueue("aaaa0003");
        for (var i = 0; i < 4; i++)
        {
            try { await qp.ProcessBatchAsync(); } catch (Exception ex) { _out.WriteLine($"tick {i}: {ex.GetType().Name}: {ex.Message}"); }
            FreeDisk();
            await qp.ProcessBatchAsync().ContinueWith(_ => { });
        }
        _out.WriteLine($"Graph attempts in 4 ticks despite Retry-After 5 min: {sends}");
        _out.WriteLine(File.ReadAllText(meta));
        FreeDisk();
    }

    [Fact]
    public async Task E4b_DiskFullAfterTransientFailure_RetriedEveryTick()
    {
        Skip.IfNot(Directory.Exists(SmallDisk));
        var sends = 0;
        var qp = Create(Client(() => { sends++; FillDisk(); throw new TimeoutException("Graph send timed out"); }));
        var meta = Enqueue("aaaa0006");
        for (var i = 0; i < 4; i++)
        {
            try { await qp.ProcessBatchAsync(); } catch (Exception ex) { _out.WriteLine($"tick {i}: {ex.GetType().Name}"); }
            FreeDisk();
        }
        _out.WriteLine($"Graph attempts in 4 polling ticks (no back-off persisted): {sends}");
        _out.WriteLine(File.ReadAllText(meta));
    }

    [Fact]
    public async Task E2_ShutdownDuringQuarantine_NdrAndAdminNoticeLost()
    {
        using var cts = new CancellationTokenSource();
        var metrics = Substitute.For<IMetricsService>();
        metrics.RecordEmailFailedAsync(default!, default!, default!, default!, default, default, default)
            .ReturnsForAnyArgs(_ => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });
        var notify = Substitute.For<IAdminNotificationService>();
        var qp = Create(Client(() => throw new GraphDeliveryException("HTTP 400 ErrorInvalidRecipients", true, errorCode: "ErrorInvalidRecipients")), metrics, notify);
        Enqueue("aaaa0004");
        try { await qp.ProcessBatchAsync(cts.Token); } catch (OperationCanceledException) { _out.WriteLine("stopped"); }
        // service restarts:
        await Create(Client(() => Task.FromResult(new GraphDeliveryResult("sendMail", 0, 0))), notify: notify).ProcessBatchAsync();
        var inQueue = Directory.GetFiles(Path.Combine(_dir, "queue")).Length;
        var inFailed = Directory.GetFiles(Path.Combine(_dir, "failed")).Length;
        var ndrs = notify.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IAdminNotificationService.SendNdrAsync));
        _out.WriteLine($"queue files: {inQueue}, failed files: {inFailed}, NDRs sent: {ndrs}");
    }

    [Fact]
    public async Task E3_ZeroByteEml_IsSentAnyway()
    {
        byte[]? sent = null;
        var c = Substitute.For<IGraphApiClient>();
        c.SendAsync(default!, default!, default!, default!, default, default, default, default)
         .ReturnsForAnyArgs(ci => { sent = ci.ArgAt<byte[]>(0); return new GraphDeliveryResult("sendMail", 0, 0); });
        var qp = Create(c);
        Enqueue("aaaa0005");
        File.WriteAllBytes(Path.Combine(_dir, "queue", "aaaa0005.eml"), []); // power-loss artefact
        await qp.ProcessBatchAsync();
        _out.WriteLine($"handed to Graph: {(sent is null ? "nothing" : sent.Length + " bytes")}");
    }
}

internal static class Skip { public static void IfNot(bool c) { if (!c) throw new InvalidOperationException("tmpfs missing"); } }
