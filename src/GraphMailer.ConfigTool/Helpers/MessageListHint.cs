using GraphMailer.ConfigTool.Data;
namespace GraphMailer.ConfigTool.Helpers;

/// <summary>
/// The line under the Messages list that explains why it is empty or incomplete. An empty list
/// must never look like "no mail was sent" when the real reason is that nothing could be read or
/// nothing was recorded.
/// </summary>
internal static class MessageListHint
{
    /// <summary>The hint to show, or null when the list speaks for itself.</summary>
    internal static string? Build(
        int rowCount, bool searching, MessageListFilter filter, bool archiveSent,
        bool metricsEnabled, bool databaseExists, string? readError)
    {
        // A read error matters even with rows on screen: the list is then incomplete.
        if (readError is not null)
            return $"The message history could not be read, so the list may be incomplete: {readError}";

        if (rowCount > 0 || searching) return null;

        if (!metricsEnabled)
            return "Mail statistics are off (Monitoring page), so no message history is recorded. " +
                   "Only messages still in the mail folders are listed" +
                   (archiveSent ? "." : ", and delivered mail is not archived (Mail queue page).");

        if (!databaseExists)
            return "No message history recorded yet. It starts with the first message the service handles.";

        return filter switch
        {
            MessageListFilter.All => "No messages recorded yet. Messages appear here once the service has handled them. " +
                                     "Their history is kept as long as the mail statistics.",
            MessageListFilter.Sent when !archiveSent =>
                "No delivered messages recorded yet. Delivered messages appear here once the service " +
                "has handled them. Their history is kept as long as the mail statistics.",
            _ => null,
        };
    }
}
