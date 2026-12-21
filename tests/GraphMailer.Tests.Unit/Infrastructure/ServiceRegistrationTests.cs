using System.Runtime.CompilerServices;
using System.Xml.Linq;
using GraphMailer.Service.Infrastructure;

namespace GraphMailer.Tests.Unit.Infrastructure;

/// <summary>
/// The service is registered by the MSI, by <c>GraphMailer.exe --install</c> and by the Install
/// button on the Status page. The last two use <see cref="ServiceRegistration"/>; these tests keep
/// it in step with the MSI, so all three install the same service with the same crash recovery.
/// </summary>
public sealed class ServiceRegistrationTests
{
    private static readonly XNamespace Wix = "http://wixtoolset.org/schemas/v4/wxs";
    private static readonly XNamespace Util = "http://wixtoolset.org/schemas/v4/wxs/util";

    private static XDocument Package([CallerFilePath] string here = "")
        => XDocument.Load(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "installer", "Package.wxs")));

    [Fact]
    public void Name_display_name_and_description_match_the_msi()
    {
        var install = Package().Descendants(Wix + "ServiceInstall").Single();

        install.Attribute("Name")!.Value.Should().Be(ServiceRegistration.Name);
        install.Attribute("DisplayName")!.Value.Should().Be(ServiceRegistration.DisplayName);
        install.Attribute("Description")!.Value.Should().Be(ServiceRegistration.Description);
    }

    [Fact]
    public void Recovery_actions_match_the_msi()
    {
        var config = Package().Descendants(Util + "ServiceConfig").Single();
        var delayMs = int.Parse(config.Attribute("RestartServiceDelayInSeconds")!.Value) * 1000;
        var resetSeconds = int.Parse(config.Attribute("ResetPeriodInDays")!.Value) * 86400;

        config.Attribute("FirstFailureActionType")!.Value.Should().Be("restart");
        config.Attribute("SecondFailureActionType")!.Value.Should().Be("restart");
        config.Attribute("ThirdFailureActionType")!.Value.Should().Be("restart");
        ServiceRegistration.RecoveryArguments.Should().Be(
            $"failure \"GraphMailer\" reset= {resetSeconds} actions= restart/{delayMs}/restart/{delayMs}/restart/{delayMs}");
    }

    [Fact]
    public void CreateArguments_quote_the_path_and_start_automatically()
    {
        ServiceRegistration.CreateArguments(@"C:\Program Files\GraphMailer\GraphMailer.exe").Should().Be(
            "create \"GraphMailer\" binPath= \"C:\\Program Files\\GraphMailer\\GraphMailer.exe\" start= auto DisplayName= \"GraphMailer SMTP Relay\"");
    }
}
