using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The ConfigTool runs elevated; a browser it starts directly would too. Web pages, help pages
/// and folders are therefore handed to the Windows shell, which opens them as the signed-in user.
/// </summary>
public sealed class ExternalLinkTests
{
    private const string Explorer = @"C:\Windows\explorer.exe";

    [Theory]
    [InlineData("https://login.microsoftonline.com/common/oauth2/v2.0/authorize?client_id=abc&scope=a%20b&state=x%2Cy")]
    [InlineData("http://localhost:5000/")]
    [InlineData(@"C:\Program Files\GraphMailer\help\index.html")]
    [InlineData(@"C:\ProgramData\GraphMailer\logs")]
    public void BuildStartInfo_ElevatedAndShellCanCarryTheTarget_GoesThroughExplorer(string target)
    {
        var info = ExternalLink.BuildStartInfo(target, elevated: true, Explorer);

        info.FileName.Should().Be(Explorer);
        info.Arguments.Should().Be($"\"{target}\"");
        info.UseShellExecute.Should().BeFalse();
    }

    [Fact]
    public void BuildStartInfo_NotElevated_OpensTheTargetDirectly()
    {
        var info = ExternalLink.BuildStartInfo("https://example.com/", elevated: false, Explorer);

        info.FileName.Should().Be("https://example.com/");
        info.UseShellExecute.Should().BeTrue();
    }

    [Fact]
    public void BuildStartInfo_ExplorerNotFound_OpensTheTargetDirectly()
    {
        var info = ExternalLink.BuildStartInfo("https://example.com/", elevated: true, explorerPath: null);

        info.FileName.Should().Be("https://example.com/");
        info.UseShellExecute.Should().BeTrue();
    }

    [Fact]
    public void BuildStartInfo_TargetLongerThanExplorerPassesOn_IsOpenedDirectly()
    {
        var atLimit = "https://example.com/?q=" + new string('a', ExternalLink.MaxShellTargetLength - 23);
        var tooLong = atLimit + "b";

        atLimit.Length.Should().Be(ExternalLink.MaxShellTargetLength);
        ExternalLink.CanGoThroughShell(atLimit).Should().BeTrue();
        ExternalLink.CanGoThroughShell(tooLong).Should().BeFalse();
        ExternalLink.BuildStartInfo(tooLong, elevated: true, Explorer).FileName.Should().Be(tooLong);
    }

    [Theory]
    [InlineData("https://example.com/?a=1,2")]                 // comma: explorer would split it
    [InlineData("https://example.com/\" /select,C:\\Windows")] // quote: would end the argument
    [InlineData("ms-settings:windowsupdate")]                  // other schemes are not passed on
    [InlineData("file.html")]                                  // relative path
    [InlineData("")]
    public void BuildStartInfo_TargetTheShellCommandLineCannotCarry_IsNotPassedToExplorer(string target)
    {
        ExternalLink.CanGoThroughShell(target).Should().BeFalse();

        if (target.Length > 0)
            ExternalLink.BuildStartInfo(target, elevated: true, Explorer).FileName.Should().Be(target);
    }
}
