using Microsoft.Extensions.Logging;
using SmtpServer;

namespace GraphMailer.Service.Infrastructure.Smtp;

/// <summary>
/// Ties every log line of one SMTP session together. A client that keeps several connections
/// open from the same address (an invoice program that opens the next connection in advance,
/// a scanner sending in parallel) otherwise leaves interleaved lines that differ only in time:
/// which connection delivered a message, or which one received an error, could not be told apart.
/// <para>
/// Each session gets a short id from the library's session GUID. It is attached as a logging
/// scope, so every line written while the scope is open carries it, including the
/// <c>[MailQueue] Queued</c> line of the message the session delivers. The log files print it
/// at the end of the message (<see cref="FileOutputTemplate"/>); lines outside a session have
/// no such property and print nothing there.
/// </para>
/// </summary>
internal static class SmtpSessionLog
{
    /// <summary>Name of the logging property that holds the session suffix.</summary>
    internal const string Property = "SmtpSession";

    /// <summary>
    /// Output template of the service's log files: Serilog's default, plus the session suffix
    /// after the message. The ConfigTool's log reader expects the part before the message
    /// unchanged.
    /// </summary>
    internal const string FileOutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{" + Property + ":l}{NewLine}{Exception}";

    /// <summary>Context property that collects the queue ids of the messages a session delivered.</summary>
    internal const string MessagesKey = "Log:QueuedMessages";

    /// <summary>The short session id: the first 8 hex digits of the library's session GUID.</summary>
    internal static string Id(ISessionContext context) => Id(context.SessionId);

    internal static string Id(Guid sessionId) => sessionId.ToString("N")[..8];

    /// <summary>The text printed after each message of the session.</summary>
    internal static string Suffix(string id) => $" (session {id})";

    /// <summary>Opens the session's logging scope; dispose it when the callback ends.</summary>
    internal static IDisposable? Begin(ILogger logger, ISessionContext context) =>
        logger.BeginScope(new Dictionary<string, object> { [Property] = Suffix(Id(context)) });

    /// <summary>Remembers that the session delivered <paramref name="messageId"/> to the queue.</summary>
    internal static void AddQueuedMessage(ISessionContext context, string messageId)
    {
        if (context.Properties.TryGetValue(MessagesKey, out var value) && value is List<string> list)
            list.Add(messageId);
        else
            context.Properties[MessagesKey] = new List<string> { messageId };
    }

    /// <summary>Queue ids of the messages the session delivered, comma-separated; "none" when there are none.</summary>
    internal static string QueuedMessages(ISessionContext context) =>
        context.Properties.TryGetValue(MessagesKey, out var value) && value is List<string> { Count: > 0 } list
            ? string.Join(",", list)
            : "none";
}
