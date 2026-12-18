using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GraphMailer.Service.Infrastructure.Security;

/// <summary>What Windows Firewall holds for the rule the installer creates.</summary>
/// <param name="Enabled">Whether at least one rule of that name is switched on.</param>
/// <param name="Profiles">The profiles the enabled rules apply to, as the firewall's bit mask.</param>
internal sealed record FirewallRuleState(bool Enabled, int Profiles)
{
    internal const int Domain = 1;
    internal const int Private = 2;
    internal const int Public = 4;
    internal const int DomainAndPrivate = Domain | Private;

    /// <summary>The rule lets connections in while the network is classified as public.</summary>
    public bool CoversPublic => Enabled && (Profiles & Public) != 0;

    /// <summary>"Domain, Private, Public" — for display.</summary>
    public string Describe()
    {
        if (!Enabled) return "switched off";
        var names = new List<string>();
        if ((Profiles & Domain) != 0) names.Add("Domain");
        if ((Profiles & Private) != 0) names.Add("Private");
        if ((Profiles & Public) != 0) names.Add("Public");
        return names.Count == 0 ? "no network profile" : string.Join(", ", names);
    }
}

/// <summary>
/// The inbound Windows Firewall rule the installer registers for the service
/// (installer\Package.wxs). It is bound to the program, not to ports, so it opens every listener.
/// <para>
/// A new installation limits it to domain and private networks. An installation that existed
/// before keeps the profiles it had, because a server without a domain is often classified as
/// "public" and would stop receiving mail. This class reads the rule for the recommendation and
/// narrows it when the operator asks for that.
/// </para>
/// </summary>
internal static class InstallerFirewallRule
{
    /// <summary>The rule's name. Must match <c>fw:FirewallException/@Name</c> in Package.wxs.</summary>
    internal const string RuleName = "GraphMailer SMTP Relay";

    /// <summary>Where the installer remembers the profiles, so an update re-creates the rule with them.</summary>
    internal const string InstallKeyPath = @"SOFTWARE\GraphMailer\Install";
    internal const string ProfilesValueName = "FirewallProfiles";

    /// <summary>
    /// The rule as Windows Firewall holds it, or null when there is none (not installed by the
    /// MSI, removed by hand) or it cannot be read.
    /// </summary>
    internal static FirewallRuleState? Read()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            return ForEachRule(null);
        }
        catch (Exception)
        {
            // Firewall service stopped, COM not available: unknown, so no advice either way.
            return null;
        }
    }

    /// <summary>
    /// Limits the rule to domain and private networks and records that for later updates.
    /// Needs administrator rights. Returns the rule as it is afterwards, null when there is none.
    /// </summary>
    internal static FirewallRuleState? RestrictToDomainAndPrivate()
    {
        if (!OperatingSystem.IsWindows()) return null;

        var state = ForEachRule(FirewallRuleState.DomainAndPrivate);
        if (state is null) return null;

        using var key = Registry.LocalMachine.CreateSubKey(InstallKeyPath);
        key.SetValue(ProfilesValueName, FirewallRuleState.DomainAndPrivate.ToString(), RegistryValueKind.String);
        return state;
    }

    /// <summary>Combines the given rule readings the way <see cref="Read"/> reports them.</summary>
    internal static FirewallRuleState? Combine(IEnumerable<(bool Enabled, int Profiles)> rules)
    {
        var found = false;
        var enabled = false;
        var profiles = 0;
        foreach (var rule in rules)
        {
            found = true;
            if (!rule.Enabled) continue;
            enabled = true;
            profiles |= rule.Profiles;
        }

        return found ? new FirewallRuleState(enabled, enabled ? profiles : 0) : null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static FirewallRuleState? ForEachRule(int? newProfiles)
    {
        var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!;
        object? policy = null;
        object? rules = null;
        try
        {
            policy = Activator.CreateInstance(type)
                     ?? throw new InvalidOperationException("Windows Firewall is not available.");
            rules = ((dynamic)policy).Rules;

            var readings = new List<(bool, int)>();
            foreach (dynamic rule in (System.Collections.IEnumerable)rules)
            {
                try
                {
                    if (!string.Equals((string?)rule.Name, RuleName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    // Only the installer's own rule: inbound and bound to a program.
                    if ((int)rule.Direction != 1)
                        continue;

                    if (newProfiles is { } wanted && (bool)rule.Enabled)
                        rule.Profiles = wanted;

                    readings.Add(((bool)rule.Enabled, (int)rule.Profiles));
                }
                finally
                {
                    if (Marshal.IsComObject(rule)) Marshal.ReleaseComObject(rule);
                }
            }

            return Combine(readings);
        }
        finally
        {
            if (rules is not null && Marshal.IsComObject(rules)) Marshal.ReleaseComObject(rules);
            if (policy is not null && Marshal.IsComObject(policy)) Marshal.ReleaseComObject(policy);
        }
    }
}
