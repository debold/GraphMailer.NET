using FluentAssertions;
using GraphMailer.ConfigTool.Services;

namespace GraphMailer.Tests.Unit.ConfigTool;

public sealed class MailboxScopeScriptGeneratorTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 21, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Generate_NamesTheAppTheGroupAndBothMailRoles()
    {
        var script = MailboxScopeScriptGenerator.Generate(
            " 11111111-2222-3333-4444-555555555555 ", "relay-senders@contoso.com", "1.8.0.1", Now);

        script.Should().Contain("$AppId      = '11111111-2222-3333-4444-555555555555'");
        script.Should().Contain("$ScopeGroup = 'relay-senders@contoso.com'");
        script.Should().Contain("'Application Mail.Send', 'Application Mail.ReadWrite'");
        script.Should().Contain("New-ManagementScope -Name $ScopeName -RecipientRestrictionFilter $filter");
        script.Should().Contain("MemberOfGroup -eq '$($group.DistinguishedName)'");
        script.Should().Contain("Generated 2026-12-18 21:00 UTC by the GraphMailer Configuration Tool 1.8.0.1");
    }

    [Fact]
    public void Generate_SaysThatEntraStillHasToBeChanged()
    {
        var script = MailboxScopeScriptGenerator.Generate("app", "g@contoso.com", "1", Now);

        script.Should().Contain("The limit is NOT in effect yet");
        script.Should().Contain("remove Mail.Send and Mail.ReadWrite");
        script.Should().NotContain("Remove-MgServicePrincipalAppRoleAssignment", "the script changes nothing in Entra ID");
    }

    [Fact]
    public void Generate_NoGroupYet_LeavesAPlaceholder()
        => MailboxScopeScriptGenerator.Generate("app", "  ", "1", Now)
            .Should().Contain("$ScopeGroup = 'graphmailer-senders@contoso.com'");

    [Fact]
    public void Generate_QuoteInAGroupName_CannotEndTheString()
        => MailboxScopeScriptGenerator.Generate("app", "o'brien@contoso.com'; Remove-Mailbox x; '", "1", Now)
            .Should().Contain("$ScopeGroup = 'o''brien@contoso.com''; Remove-Mailbox x; '''");
}
