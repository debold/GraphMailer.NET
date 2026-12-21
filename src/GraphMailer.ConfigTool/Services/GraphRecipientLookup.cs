using Microsoft.Graph;
using Microsoft.Graph.Models;
using System.Threading;

namespace GraphMailer.ConfigTool.Services;

/// <summary>One mail-enabled group offered for SendAs selection.</summary>
internal sealed record MailEnabledGroup(string DisplayName, string Address);

/// <summary>
/// Lists the tenant's mail-enabled groups so the SendAs script can be narrowed to a chosen set.
///
/// Groups are the only sender type that can be enumerated here: mail-enabled public folders have
/// no Graph API at all, dynamic distribution groups are not exposed either, and Graph offers no
/// reliable way to ask whether a user has a mailbox. Those are covered by the all-objects script
/// variant or by entering the addresses by hand.
///
/// Needs the Group.Read.All application permission.
/// </summary>
internal static class GraphRecipientLookup
{
    internal static async Task<IReadOnlyList<MailEnabledGroup>> ListMailEnabledGroupsAsync(
        string tenantId,
        string clientId,
        string? clientSecret,
        string? certThumbprint,
        CancellationToken ct)
    {
        using var graph = await GraphAppSignIn.CreateClientAsync(tenantId, clientId, clientSecret, certThumbprint, ct);

        var page = await graph.Groups.GetAsync(rc =>
        {
            rc.QueryParameters.Filter = "mailEnabled eq true";
            rc.QueryParameters.Select = ["id", "displayName", "mail"];
            rc.QueryParameters.Top = 999;
        }, ct);

        var groups = new List<MailEnabledGroup>();
        if (page is null) return groups;

        var iterator = PageIterator<Group, GroupCollectionResponse>.CreatePageIterator(
            graph, page,
            group =>
            {
                if (!string.IsNullOrWhiteSpace(group.Mail))
                    groups.Add(new MailEnabledGroup(group.DisplayName ?? group.Mail, group.Mail));
                return true;
            });

        await iterator.IterateAsync(ct);

        return [.. groups.OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)];
    }
}
