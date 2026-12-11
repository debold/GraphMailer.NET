using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// The SMTP page's timeout fields. Whatever is typed, the saved pair must pass the service's
/// SmtpOptionsValidator — a refused value would keep every listener down.
/// </summary>
public sealed class SmtpTimeoutInputTests
{
    [Fact]
    public void Parse_ValidValues_AreKept()
    {
        SmtpTimeoutInput.Parse("900", "1800").Should().Be((900, 1800));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("abc", "x")]
    [InlineData("29", "59")]
    [InlineData("3601", "7201")]
    public void Parse_InvalidValues_FallBackToDefaults(string idle, string session)
    {
        SmtpTimeoutInput.Parse(idle, session).Should().Be((300, 600));
    }

    [Fact]
    public void Parse_SessionBelowIdle_IsRaisedToIdle()
    {
        SmtpTimeoutInput.Parse("1200", "600").Should().Be((1200, 1200));
    }
}
