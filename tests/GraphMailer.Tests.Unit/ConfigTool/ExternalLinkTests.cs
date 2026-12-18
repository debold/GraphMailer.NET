using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The ConfigTool runs elevated; a browser it starts directly would too. Web pages, help pages
/// and folders are therefore handed to the desktop's Explorer, which opens them as the signed-in
/// user, and opened directly only when that is not possible.
/// </summary>
public sealed class ExternalLinkTests
{
    private const string SignInUrl =
        "https://login.microsoftonline.com/common/oauth2/v2.0/authorize?client_id=abc&scope=a%20b+c&state=x%2Cy==";

    [Theory]
    [InlineData(SignInUrl)]
    [InlineData("http://localhost:5000/")]
    [InlineData("https://example.com/?a=1,2")]                  // commas no longer matter
    [InlineData(@"C:\Program Files\GraphMailer\help\index.html")]
    [InlineData(@"C:\ProgramData\GraphMailer\logs")]
    public void UseDesktopShell_ElevatedWebAddressOrFullPath_IsTrue(string target)
    {
        ExternalLink.UseDesktopShell(target, elevated: true).Should().BeTrue();
    }

    [Fact]
    public void UseDesktopShell_LongSignInAddress_IsTrue()
    {
        var url = SignInUrl + "&pad=" + new string('a', 4000);

        ExternalLink.UseDesktopShell(url, elevated: true).Should().BeTrue();
    }

    [Fact]
    public void UseDesktopShell_NotElevated_IsFalse()
    {
        ExternalLink.UseDesktopShell("https://example.com/", elevated: false).Should().BeFalse();
    }

    [Theory]
    [InlineData("ms-settings:windowsupdate")] // other schemes are not passed on
    [InlineData("file.html")]                 // relative path
    [InlineData("")]
    [InlineData("   ")]
    public void UseDesktopShell_OtherTargets_IsFalse(string target)
    {
        ExternalLink.UseDesktopShell(target, elevated: true).Should().BeFalse();
    }

    [Fact]
    public void Open_Elevated_GoesThroughTheDesktopShellOnly()
    {
        var shell = new List<string>();
        var direct = new List<string>();

        ExternalLink.Open(SignInUrl, elevated: true, shell.Add, direct.Add, _ => throw new InvalidOperationException());

        shell.Should().Equal(SignInUrl);
        direct.Should().BeEmpty();
    }

    [Fact]
    public void Open_DesktopShellFails_OpensDirectlyAndLogs()
    {
        var direct = new List<string>();
        var logged = new List<Exception>();
        var failure = new InvalidOperationException("no desktop");

        ExternalLink.Open(SignInUrl, elevated: true, _ => throw failure, direct.Add, logged.Add);

        direct.Should().Equal(SignInUrl);
        logged.Should().ContainSingle().Which.Should().BeSameAs(failure);
    }

    [Fact]
    public void Open_NotElevated_OpensDirectly()
    {
        var shell = new List<string>();
        var direct = new List<string>();

        ExternalLink.Open("https://example.com/", elevated: false, shell.Add, direct.Add, _ => { });

        shell.Should().BeEmpty();
        direct.Should().Equal("https://example.com/");
    }
}
