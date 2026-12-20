// THROWAWAY: mutation fuzzing of the parse/convert path a queued message takes before Graph.
using System.Text;
using GraphMailer.Service.Services;
using MimeKit;
using Xunit.Abstractions;

namespace GraphMailer.Tests.Integration.Experiments;

public sealed class MimeFuzzExperiments(ITestOutputHelper output)
{
    private static readonly string[] Seeds =
    [
        "From: a@x.test\r\nTo: b@y.test\r\nSubject: hi\r\nMessage-ID: <1@x>\r\n\r\nbody\r\n",
        "From: \"A\" <a@x.test>\r\nTo: b@y.test, c@y.test\r\nCc: d@y.test\r\nSubject: =?utf-8?B?w6TDtsO8?=\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"XX\"\r\n\r\n--XX\r\nContent-Type: multipart/alternative; boundary=\"YY\"\r\n\r\n--YY\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nplain\r\n--YY\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<b>html</b><img src=\"cid:img1\">\r\n--YY--\r\n--XX\r\nContent-Type: image/png\r\nContent-ID: <img1>\r\nContent-Disposition: inline; filename=\"a.png\"\r\nContent-Transfer-Encoding: base64\r\n\r\niVBORw0KGgo=\r\n--XX\r\nContent-Type: application/pdf; name=\"r.pdf\"\r\nContent-Disposition: attachment; filename*=utf-8''%C3%A4.pdf\r\nContent-Transfer-Encoding: base64\r\n\r\nJVBERi0xLjQK\r\n--XX\r\nContent-Type: message/rfc822\r\n\r\nFrom: z@z\r\nSubject: inner\r\n\r\ninner body\r\n--XX--\r\n",
        "From: a@x.test\r\nTo: b@y.test\r\nContent-Type: application/ms-tnef; name=winmail.dat\r\nContent-Transfer-Encoding: uuencode\r\nReply-To: <>\r\nSender: s@x.test\r\nX-Custom: v\r\n\r\nbegin 644 x\r\n#86)C\r\n`\r\nend\r\n",
    ];

    private static readonly string[] Tokens =
    [
        "\r\n", "\r\n\r\n", ";", "\"", "<", ">", "=?", "?=", "=?utf-8?Q?", "--XX", "--XX--", "boundary=", "charset=x-unknown",
        "Content-Type: multipart/mixed; boundary=\"XX\"\r\n", "Content-Transfer-Encoding: base64\r\n", "filename*0*=", "\0", "\u00ff",
        "Content-Disposition: attachment\r\n", "Content-ID: <>\r\n", "To: ,,,@,\r\n", "From: \r\n", "Date: Feb 31 9999\r\n",
        new string('A', 5000), "=\r\n", "%", "\\", "(", ")", "@", ":", "message/rfc822", "text/calendar; method=REQUEST",
    ];

    [Fact]
    public void Fuzz()
    {
        var rnd = new Random(20261220);
        var failures = new Dictionary<string, (int Count, string Sample)>();
        var iterations = int.TryParse(Environment.GetEnvironmentVariable("FUZZ_N"), out var n) ? n : 200_000;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long slowest = 0;
        for (var i = 0; i < iterations; i++)
        {
            var sb = new StringBuilder(Seeds[rnd.Next(Seeds.Length)]);
            var muts = rnd.Next(1, 8);
            for (var m = 0; m < muts; m++)
            {
                var pos = rnd.Next(sb.Length + 1);
                switch (rnd.Next(4))
                {
                    case 0: sb.Insert(pos, Tokens[rnd.Next(Tokens.Length)]); break;
                    case 1: if (pos < sb.Length) sb.Remove(pos, Math.Min(rnd.Next(1, 20), sb.Length - pos)); break;
                    case 2: if (pos < sb.Length) sb[pos] = (char)rnd.Next(0, 256); break;
                    case 3: sb.Insert(pos, sb.ToString(rnd.Next(sb.Length), 0)); break;
                }
            }
            var bytes = Encoding.Latin1.GetBytes(sb.ToString());
            var t0 = sw.ElapsedMilliseconds;
            string stage = "load";
            try
            {
                MailQueueWriter.ExtractMessageInfo(bytes, ["b@y.test"]);
                using var ms = new MemoryStream(bytes);
                var mime = MimeMessage.Load(ms);
                stage = "split";
                var split = MimeMessageSplitter.Split(mime);
                stage = "collect";
                var (small, large) = GraphApiClient.CollectAttachments(split);
                GraphApiClient.EstimateBodyBytes(split);
                stage = "envelope";
                GraphApiClient.FindNonEnvelopeRecipients(mime, ["b@y.test"]);
                stage = "build";
                GraphApiClient.BuildMessage(mime, small, ["b@y.test"]);
                GraphApiClient.BuildMessage(mime, small, ["b@y.test"], GraphApiClient.MessageFidelity.WithoutOptionalExtras);
            }
            catch (Exception ex)
            {
                var key = $"{stage}: {ex.GetType().Name} @ {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}";
                failures[key] = failures.TryGetValue(key, out var f) ? (f.Count + 1, f.Sample) : (1, sb.ToString()[..Math.Min(400, sb.Length)] + " | " + ex.Message);
            }
            slowest = Math.Max(slowest, sw.ElapsedMilliseconds - t0);
        }
        output.WriteLine($"{iterations} inputs in {sw.Elapsed.TotalSeconds:0.0}s, slowest {slowest} ms, distinct failures {failures.Count}");
        foreach (var (k, v) in failures.OrderByDescending(kv => kv.Value.Count))
            output.WriteLine($"[{v.Count}] {k}\n    {v.Sample.Replace("\r", "\\r").Replace("\n", "\\n")}");
    }
}
