using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>
/// Whatever the SMTP page saves must pass the service's validator — a refused value keeps every
/// listener down.
/// </summary>
public sealed class SmtpConnectionLimitInputTests
{
    [Theory]
    [InlineData("200", "50", 200, 50)]
    [InlineData("0", "0", 0, 0)]
    [InlineData("10000", "10000", 10000, 10000)]
    [InlineData("0", "75", 0, 75)]        // no total limit: the per-address limit stands
    public void Parse_ValuesInRange_AreKept(string total, string perIp, int expectedTotal, int expectedPerIp)
        => SmtpConnectionLimitInput.Parse(total, perIp).Should().Be((expectedTotal, expectedPerIp));

    [Theory]
    [InlineData("", "", 200, 50)]
    [InlineData("abc", "-3", 200, 50)]
    [InlineData("10001", "99999", 200, 50)]
    [InlineData(null, null, 200, 50)]
    public void Parse_InvalidOrOutOfRange_FallsBackToTheDefaults(string? total, string? perIp, int expectedTotal, int expectedPerIp)
        => SmtpConnectionLimitInput.Parse(total, perIp).Should().Be((expectedTotal, expectedPerIp));

    [Fact]
    public void Parse_PerAddressAboveTotal_IsLoweredToTheTotal()
        => SmtpConnectionLimitInput.Parse("20", "50").Should().Be((20, 20));

    [Fact]
    public void Parse_Result_AlwaysPassesTheServiceValidator()
    {
        var validator = new GraphMailer.Service.Infrastructure.Validation.SmtpOptionsValidator(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GraphMailer.Service.Infrastructure.Validation.SmtpOptionsValidator>.Instance);

        foreach (var (total, perIp) in new[] { ("", ""), ("0", "0"), ("-1", "x"), ("10000", "1"), ("5", "9999"), ("999999", "999999") })
        {
            var (t, p) = SmtpConnectionLimitInput.Parse(total, perIp);
            validator.Validate(null, new GraphMailer.Service.Configuration.SmtpOptions { MaxConnections = t, MaxConnectionsPerIp = p })
                .Succeeded.Should().BeTrue($"'{total}' / '{perIp}' must be saved as something the service accepts");
        }
    }
}
