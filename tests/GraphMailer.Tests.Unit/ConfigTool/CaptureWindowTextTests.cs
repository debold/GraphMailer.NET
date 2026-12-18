using GraphMailer.ConfigTool.Helpers;

namespace GraphMailer.Tests.Unit.ConfigTool;

/// <summary>The users list says until when "capture the next password" stays open.</summary>
public sealed class CaptureWindowTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(60);

    [Fact]
    public void Label_CaptureOff_OffersCapture()
        => CaptureWindowText.Label(false, null, Now).Should().Be("Capture");

    [Fact]
    public void Label_SwitchedOnButNotSavedYet_HasNoEndTime()
        => CaptureWindowText.Label(true, null, Now).Should().Be("Capturing…");

    [Fact]
    public void Label_WindowOpen_NamesTheLocalEndTime()
    {
        var end = Now.AddMinutes(45);

        CaptureWindowText.Label(true, end, Now)
            .Should().Be("Capturing until " + end.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Label_WindowEndsOnAnotherDay_IncludesTheDate()
    {
        var end = Now.AddHours(30);

        CaptureWindowText.Label(true, end, Now)
            .Should().Contain(end.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Label_WindowPassed_SaysSo()
        => CaptureWindowText.Label(true, Now.AddMinutes(-1), Now).Should().Be("Capture ended");

    [Fact]
    public void Tooltip_WindowOpen_WarnsThatAnyPasswordIsAccepted()
        => CaptureWindowText.Tooltip(true, Now.AddMinutes(10), Now, Window).Should().Contain("ANY password");

    [Fact]
    public void Tooltip_CaptureOff_NamesTheLengthOfTheWindow()
        => CaptureWindowText.Tooltip(false, null, Now, Window).Should().Contain("60 minutes");

    [Fact]
    public void Tooltip_WindowPassed_ExplainsHowToReopen()
        => CaptureWindowText.Tooltip(true, Now.AddMinutes(-1), Now, Window).Should().Contain("ended");
}
