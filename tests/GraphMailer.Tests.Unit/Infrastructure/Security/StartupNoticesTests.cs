using GraphMailer.Service.Infrastructure.Security;

namespace GraphMailer.Tests.Unit.Infrastructure.Security;

public class StartupNoticesTests
{
    [Fact]
    public void Replay_WritesEveryNoticeInOrderWithItsSeverity()
    {
        var notices = new StartupNotices();
        notices.Add(HardeningSeverity.Information, "first");
        notices.Add(HardeningSeverity.Warning, "second");
        notices.Add(HardeningSeverity.Error, "third");
        var written = new List<(HardeningSeverity, string)>();

        notices.Replay((severity, message) => written.Add((severity, message)));

        written.Should().Equal(
            (HardeningSeverity.Information, "first"),
            (HardeningSeverity.Warning, "second"),
            (HardeningSeverity.Error, "third"));
    }

    [Fact]
    public void Replay_SecondCall_WritesNothing()
    {
        var notices = new StartupNotices();
        notices.Add(HardeningSeverity.Warning, "once");
        notices.Replay((_, _) => { });
        var written = 0;

        notices.Replay((_, _) => written++);

        written.Should().Be(0);
        notices.Count.Should().Be(0);
    }

    [Fact]
    public void Replay_NothingAdded_WritesNothing()
    {
        var written = 0;

        new StartupNotices().Replay((_, _) => written++);

        written.Should().Be(0);
    }
}
