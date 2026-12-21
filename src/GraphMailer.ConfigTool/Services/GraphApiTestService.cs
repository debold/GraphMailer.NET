using GraphMailer.Service.Services.Reporting;
using Microsoft.Graph.Models;
using Microsoft.Graph.Users.Item.SendMail;
using System.Threading;

namespace GraphMailer.ConfigTool.Services;

/// <summary>
/// Sends a single test email via Microsoft Graph API using the credentials
/// currently configured in the ConfigTool (without requiring a saved config file).
/// </summary>
internal static class GraphApiTestService
{
    /// <param name="tenantId">Entra ID Tenant ID.</param>
    /// <param name="clientId">Application (client) ID.</param>
    /// <param name="clientSecret">Client secret — pass null when using certificate auth.</param>
    /// <param name="certThumbprint">Certificate thumbprint — pass null when using secret auth.</param>
    /// <param name="from">Sender address (must be a licensed mailbox in the tenant).</param>
    /// <param name="to">Recipient address.</param>
    /// <param name="subjectPrefix">
    /// The configured notification subject prefix (Notifications page). The test mail carries the
    /// same prefix as every other message GraphMailer sends, so inbox rules built for the
    /// notifications also catch it.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    internal static async Task SendAsync(
        string tenantId,
        string clientId,
        string? clientSecret,
        string? certThumbprint,
        string from,
        string to,
        string? subjectPrefix,
        CancellationToken ct)
    {
        using var graphClient = await GraphAppSignIn.CreateClientAsync(
            tenantId, clientId, clientSecret, certThumbprint, ct);

        // ── Send test email ───────────────────────────────────────────────
        var bodyHtml = NotificationHtmlRenderer.Render(new NotificationEmail
        {
            Severity = NotificationSeverity.Success,
            Title = "Microsoft Graph API connection is working",
            Intro = "This is a test message from the GraphMailer Configuration Tool. " +
                    "If you received it, the connection to the Microsoft Graph API works.",
            Fields = [new("Sent at", $"{DateTime.Now:f}")],
            Kicker = "Connection test",
            FooterNote = "Sent from the Graph API page of the Configuration Tool.",
        });

        var body = new SendMailPostRequestBody
        {
            Message = new Message
            {
                Subject = NotificationSubject.Build(subjectPrefix, "Connection test"),
                Body = new ItemBody
                {
                    ContentType = BodyType.Html,
                    Content = bodyHtml,
                },
                ToRecipients =
                [
                    new Recipient
                    {
                        EmailAddress = new EmailAddress { Address = to },
                    },
                ],
            },
            SaveToSentItems = false,
        };

        await graphClient.Users[from].SendMail.PostAsync(body, cancellationToken: ct);
    }
}
