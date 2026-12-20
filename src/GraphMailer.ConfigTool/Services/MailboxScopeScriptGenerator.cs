using System.Text;

namespace GraphMailer.ConfigTool.Services;

/// <summary>
/// Builds the Exchange Online PowerShell script that limits the app registration to the mailboxes
/// GraphMailer sends from.
///
/// Mail.Send and Mail.ReadWrite granted in Entra ID are tenant-wide: the app may send as, and
/// read and change the mail of, every mailbox. Exchange Online's RBAC for Applications assigns
/// the same two permissions limited to a set of mailboxes (here: the direct members of one
/// group). The two grants add up, so the limit only holds once the tenant-wide ones are removed
/// in Entra ID; the script says so at the end instead of doing it, because that step takes
/// rights in Entra ID an Exchange administrator need not have, and an order in which sending
/// keeps working (assign, wait, test, then remove).
///
/// Nothing is executed here, for the reason given on <see cref="SendAsScriptGenerator"/>.
/// </summary>
internal static class MailboxScopeScriptGenerator
{
    internal const string ScopeName = "GraphMailer senders";

    /// <param name="clientId">Application (client) ID of the app registration.</param>
    /// <param name="scopeGroup">
    /// Address of the group whose direct members are the mailboxes GraphMailer sends from; empty
    /// leaves a placeholder to fill in.
    /// </param>
    internal static string Generate(string clientId, string? scopeGroup, string version, DateTime utcNow)
    {
        var group = string.IsNullOrWhiteSpace(scopeGroup) ? "graphmailer-senders@contoso.com" : scopeGroup.Trim();
        var sb = new StringBuilder();

        sb.AppendLine("# ---------------------------------------------------------------------------");
        sb.AppendLine("# GraphMailer.NET - limit the app registration to the sending mailboxes");
        sb.AppendLine($"# Generated {utcNow:yyyy-MM-dd HH:mm} UTC by the GraphMailer Configuration Tool {version}");
        sb.AppendLine("#");
        sb.AppendLine("# Run this in Exchange Online PowerShell as an Exchange administrator:");
        sb.AppendLine("#   Install-Module ExchangeOnlineManagement -Scope CurrentUser");
        sb.AppendLine("#");
        sb.AppendLine("# What it does: assigns Mail.Send and Mail.ReadWrite to the app in Exchange Online,");
        sb.AppendLine("# limited to the direct members of one group (RBAC for Applications). Members of");
        sb.AppendLine("# nested groups are NOT covered. Put every mailbox GraphMailer sends from into the");
        sb.AppendLine("# group: the relay mailboxes of sender routing, or every sender's own mailbox.");
        sb.AppendLine("#");
        sb.AppendLine("# Safe to run again. It changes nothing in Entra ID - see the steps at the end.");
        sb.AppendLine("# ---------------------------------------------------------------------------");
        sb.AppendLine();
        sb.AppendLine($"$AppId      = '{Escape(clientId.Trim())}'");
        sb.AppendLine($"$ScopeGroup = '{Escape(group)}'");
        sb.AppendLine($"$ScopeName  = '{ScopeName}'");
        sb.AppendLine();
        sb.AppendLine("# Object ID of the ENTERPRISE APPLICATION (not of the app registration):");
        sb.AppendLine("# Entra admin center > Enterprise applications > your app > Object ID.");
        sb.AppendLine("$ServicePrincipalObjectId = '<object id of the enterprise application>'");
        sb.AppendLine();
        sb.AppendLine("""
            $ErrorActionPreference = 'Stop'
            Connect-ExchangeOnline

            # 1. Tell Exchange about the app (a pointer to the service principal in Entra ID).
            if (-not (Get-ServicePrincipal -Identity $AppId -ErrorAction SilentlyContinue)) {
                New-ServicePrincipal -AppId $AppId -ObjectId $ServicePrincipalObjectId -DisplayName 'GraphMailer' | Out-Null
                Write-Host "Service principal registered in Exchange Online."
            }

            # 2. The scope: direct members of the group.
            $group  = Get-Group -Identity $ScopeGroup
            $filter = "MemberOfGroup -eq '$($group.DistinguishedName)'"
            if (Get-ManagementScope -Identity $ScopeName -ErrorAction SilentlyContinue) {
                Set-ManagementScope -Identity $ScopeName -RecipientRestrictionFilter $filter
            } else {
                New-ManagementScope -Name $ScopeName -RecipientRestrictionFilter $filter | Out-Null
            }
            Write-Host "Scope '$ScopeName' covers the direct members of $ScopeGroup."

            # 3. Mail.Send and Mail.ReadWrite (large attachments), limited to that scope.
            foreach ($role in 'Application Mail.Send', 'Application Mail.ReadWrite') {
                $existing = Get-ManagementRoleAssignment -Role $role -ErrorAction SilentlyContinue |
                    Where-Object { $_.CustomResourceScope -eq $ScopeName -and $_.RoleAssigneeType -eq 'ServicePrincipal' }
                if (-not $existing) {
                    New-ManagementRoleAssignment -App $AppId -Role $role -CustomResourceScope $ScopeName | Out-Null
                    Write-Host "Assigned '$role'."
                } else {
                    Write-Host "'$role' was already assigned."
                }
            }

            # 4. What Exchange now allows. Add -Resource <mailbox> to see InScope for one mailbox.
            #    This shows the Exchange assignments only, not what is granted in Entra ID.
            Test-ServicePrincipalAuthorization -Identity $AppId | Format-Table RoleName, GrantedPermissions, AllowedResourceScope

            Write-Host ''
            Write-Host 'The limit is NOT in effect yet. To finish:'
            Write-Host ' 1. Wait up to two hours (Exchange caches app permissions), then send a test'
            Write-Host '    mail from a mailbox inside the group.'
            Write-Host ' 2. Entra admin center > App registrations > your app > API permissions:'
            Write-Host '    remove Mail.Send and Mail.ReadWrite. As long as they are granted there,'
            Write-Host '    the app can still use every mailbox.'
            Write-Host ' 3. GraphMailer ConfigTool > Graph API > Manual configuration: switch on'
            Write-Host '    "Mail permissions are assigned in Exchange Online" and save, so the'
            Write-Host '    permission check stops asking for the two removed permissions.'
            """);

        return sb.ToString();
    }

    /// <summary>Single-quoted PowerShell string content.</summary>
    private static string Escape(string value) => value.Replace("'", "''");
}
