// THROWAWAY: deeply nested MIME — stack exhaustion check (runs in the test host; a crash = finding).
using System.Text;
using GraphMailer.Service.Services;
using MimeKit;
using Xunit.Abstractions;

namespace GraphMailer.Tests.Integration.Experiments;

public sealed class NestingExperiments(ITestOutputHelper output)
{
    private static byte[] Nested(int depth, bool rfc822)
    {
        var sb = new StringBuilder("From: a@x.test\r\nTo: b@y.test\r\nSubject: n\r\nMIME-Version: 1.0\r\n");
        for (var i = 0; i < depth; i++)
            sb.Append(rfc822 ? "Content-Type: message/rfc822\r\n\r\nFrom: a@x.test\r\n" : $"Content-Type: multipart/mixed; boundary=\"b{i}\"\r\n\r\n--b{i}\r\n");
        sb.Append("Content-Type: text/plain\r\n\r\nx\r\n");
        if (!rfc822) for (var i = depth - 1; i >= 0; i--) sb.Append($"--b{i}--\r\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    [Theory]
    [InlineData(1000, false)] [InlineData(10000, false)] [InlineData(50000, false)]
    [InlineData(1000, true)] [InlineData(10000, true)] [InlineData(50000, true)]
    public void DeepNesting(int depth, bool rfc822)
    {
        var bytes = Nested(depth, rfc822);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var info = MailQueueWriter.ExtractMessageInfo(bytes, ["b@y.test"]);
        var t1 = sw.ElapsedMilliseconds;
        string stage = "load";
        try
        {
            var mime = MimeMessage.Load(new MemoryStream(bytes));
            stage = "split";
            var split = MimeMessageSplitter.Split(mime);
            stage = "build";
            var (small, _) = GraphApiClient.CollectAttachments(split);
            GraphApiClient.BuildMessage(mime, small, ["b@y.test"]);
            stage = "ok";
        }
        catch (Exception ex) { stage += " " + ex.GetType().Name + ": " + ex.Message; }
        output.WriteLine($"depth {depth} rfc822={rfc822} size {bytes.Length / 1024} KB: intake {t1} ms (attachments {info.AttachmentCount}), delivery path -> {stage} in {sw.ElapsedMilliseconds - t1} ms");
    }
}
