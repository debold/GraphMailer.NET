using FluentAssertions;
using GraphMailer.Service.Infrastructure;

namespace GraphMailer.Tests.Unit.Infrastructure;

/// <summary>
/// The mail and backup folders can be moved in the configuration. Every reader resolves them
/// through <see cref="AppPaths"/>, so an unset value means the default and a set one wins.
/// </summary>
public sealed class AppPathsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveMailDir_NotConfigured_ReturnsDefault(string? configured)
        => AppPaths.ResolveMailDir(configured).Should().Be(AppPaths.MailDir);

    [Fact]
    public void ResolveMailDir_Configured_ReturnsConfiguredFolder()
        => AppPaths.ResolveMailDir(@"D:\GraphMailer\mail").Should().Be(@"D:\GraphMailer\mail");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveBackupsDir_NotConfigured_ReturnsDefault(string? configured)
        => AppPaths.ResolveBackupsDir(configured).Should().Be(AppPaths.BackupsDir);

    [Fact]
    public void ResolveBackupsDir_Configured_ReturnsConfiguredFolder()
        => AppPaths.ResolveBackupsDir(@"E:\Backups").Should().Be(@"E:\Backups");
}
