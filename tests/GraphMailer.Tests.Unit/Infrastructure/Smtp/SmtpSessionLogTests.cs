using FluentAssertions;
using GraphMailer.Service.Infrastructure.Smtp;
using Microsoft.Extensions.Logging;
using NSubstitute;
using SmtpServer;

namespace GraphMailer.Tests.Unit.Infrastructure.Smtp;

public class SmtpSessionLogTests
{
    private static ISessionContext Context(Guid? id = null)
    {
        var context = Substitute.For<ISessionContext>();
        context.SessionId.Returns(id ?? Guid.NewGuid());
        context.Properties.Returns(new Dictionary<string, object>());
        return context;
    }

    [Fact]
    public void Id_IsTheFirstEightHexDigitsOfTheSessionGuid()
    {
        var context = Context(Guid.Parse("3f2a9c1e-0000-4000-8000-000000000001"));

        SmtpSessionLog.Id(context).Should().Be("3f2a9c1e");
    }

    [Fact]
    public void Begin_OpensAScopeWithTheSessionSuffix()
    {
        var logger = Substitute.For<ILogger>();
        var context = Context(Guid.Parse("3f2a9c1e-0000-4000-8000-000000000001"));

        SmtpSessionLog.Begin(logger, context);

        logger.Received(1).BeginScope(Arg.Is<Dictionary<string, object>>(d =>
            (string)d[SmtpSessionLog.Property] == " (session 3f2a9c1e)"));
    }

    [Fact]
    public void QueuedMessages_NoneQueued_ReturnsNone()
    {
        SmtpSessionLog.QueuedMessages(Context()).Should().Be("none");
    }

    [Fact]
    public void QueuedMessages_TwoQueued_ListsBothInOrder()
    {
        var context = Context();

        SmtpSessionLog.AddQueuedMessage(context, "aaa");
        SmtpSessionLog.AddQueuedMessage(context, "bbb");

        SmtpSessionLog.QueuedMessages(context).Should().Be("aaa,bbb");
    }

    [Fact]
    public void FileOutputTemplate_KeepsTheLinePrefixTheLogReaderParses()
    {
        // The Configuration Tool's log reader expects "timestamp [LVL] message".
        SmtpSessionLog.FileOutputTemplate.Should().StartWith(
            "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}");
    }
}
