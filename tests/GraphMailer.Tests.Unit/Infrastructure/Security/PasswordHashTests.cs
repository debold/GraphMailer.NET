using FluentAssertions;
using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.Tests.Unit.Infrastructure.Security;

/// <summary>The stored form of SMTP user passwords.</summary>
public sealed class PasswordHashTests
{
    private const int FewIterations = 1000;

    [Fact]
    public void Create_ProducesTheDocumentedFormat()
    {
        var parts = PasswordHash.Create("correct horse").Split('$');

        parts.Should().HaveCount(5);
        parts[0].Should().Be("PBKDF2");
        parts[1].Should().Be("sha256");
        parts[2].Should().Be("600000");
        Convert.FromBase64String(parts[3]).Should().HaveCount(16);
        Convert.FromBase64String(parts[4]).Should().HaveCount(32);
    }

    [Fact]
    public void Verify_RightPassword_IsTrue_WrongPassword_IsFalse()
    {
        var hash = PasswordHash.Create("correct horse", FewIterations);

        PasswordHash.Verify("correct horse", hash).Should().BeTrue();
        PasswordHash.Verify("correct horsf", hash).Should().BeFalse();
        PasswordHash.Verify("", hash).Should().BeFalse();
    }

    [Fact]
    public void Create_SamePasswordTwice_GivesDifferentValues()
    {
        // A salt per password: equal passwords of two devices are not recognisable as equal.
        PasswordHash.Create("same", FewIterations).Should().NotBe(PasswordHash.Create("same", FewIterations));
    }

    [Fact]
    public void Verify_UsesTheIterationsStoredWithTheHash()
    {
        // Raising the default later must not lock out passwords stored with the old figure.
        var hash = PasswordHash.Create("pw-with-umlaut-äöü", 2500);

        hash.Should().Contain("$2500$");
        PasswordHash.Verify("pw-with-umlaut-äöü", hash).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plain-password")]
    [InlineData("ENC[abc]")]
    [InlineData("PBKDF2$")]
    [InlineData("PBKDF2$sha1$600000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("PBKDF2$sha256$12$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("PBKDF2$sha256$600000$not-base64$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("PBKDF2$sha256$600000$AAAAAAAAAAAAAAAAAAAAAA==$AAAA")]
    public void IsHash_AnythingElse_IsFalse_AndNeverVerifies(string? stored)
    {
        PasswordHash.IsHash(stored).Should().BeFalse();
        PasswordHash.Verify("anything", stored).Should().BeFalse();
    }

    [Fact]
    public void IsHash_OwnOutput_IsTrue()
        => PasswordHash.IsHash(PasswordHash.Create("x", FewIterations)).Should().BeTrue();
}
