using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.Tests.Unit.Infrastructure.Security;

/// <summary>
/// While capture is open, any password signs the user in. The window must close on time.
/// </summary>
public class PasswordCapturePolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsOpen_FlagOff_IsClosedWhateverTheTimestamp()
        => PasswordCapturePolicy.IsOpen(false, Now.AddHours(1), Now).Should().BeFalse();

    [Fact]
    public void IsOpen_BeforeTheEnd_IsOpen()
        => PasswordCapturePolicy.IsOpen(true, Now.AddMinutes(1), Now).Should().BeTrue();

    [Fact]
    public void IsOpen_ExactlyAtTheEnd_IsClosed()
        => PasswordCapturePolicy.IsOpen(true, Now, Now).Should().BeFalse();

    [Fact]
    public void IsOpen_AfterTheEnd_IsClosedAndReportedAsExpired()
    {
        PasswordCapturePolicy.IsOpen(true, Now.AddSeconds(-1), Now).Should().BeFalse();
        PasswordCapturePolicy.IsExpired(true, Now.AddSeconds(-1), Now).Should().BeTrue();
    }

    [Fact]
    public void IsExpired_FlagOff_IsNotExpired()
        => PasswordCapturePolicy.IsExpired(false, Now.AddHours(-5), Now).Should().BeFalse();

    [Fact]
    public void FlagWithoutEndTime_IsBoundedByTheWindowFromFirstSight()
    {
        // A hand-edited file: no end time. It must not stay open for good.
        var end = PasswordCapturePolicy.EndsAt(true, null);

        end.Should().NotBeNull();
        end!.Value.Should().BeCloseTo(DateTimeOffset.UtcNow + PasswordCapturePolicy.Window, TimeSpan.FromHours(1));
        PasswordCapturePolicy.IsOpen(true, null, end.Value.AddSeconds(1)).Should().BeFalse();
        PasswordCapturePolicy.IsOpen(true, null, end.Value.AddSeconds(-1)).Should().BeTrue();
    }

    [Fact]
    public void EndsAt_FlagOff_IsNull()
        => PasswordCapturePolicy.EndsAt(false, Now).Should().BeNull();

    [Fact]
    public void Window_IsSixtyMinutes_UpgradeGraceIsOneDay()
    {
        PasswordCapturePolicy.Window.Should().Be(TimeSpan.FromMinutes(60));
        PasswordCapturePolicy.UpgradeGrace.Should().Be(TimeSpan.FromHours(24));
    }
}
