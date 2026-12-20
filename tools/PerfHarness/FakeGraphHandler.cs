using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace GraphMailer.PerfHarness;

/// <summary>
/// Stands in for graph.microsoft.com at the bottom of the Graph SDK's handler pipeline, so the
/// SDK's own middleware (retry, redirect, compression) and the product's request building and
/// serialisation all run for real. Answers the calls the delivery path makes: sendMail, draft
/// create/send/delete, createUploadSession and the upload slices.
/// </summary>
internal sealed partial class FakeGraphHandler : HttpMessageHandler
{
    private readonly int _latencyMs;
    private readonly double _bandwidthMbitPerSec;
    private readonly double _throttleRate;
    private readonly int _retryAfterSeconds;
    private readonly Random _random = new(4711);
    private readonly object _randomLock = new();

    public long SendMailCalls;
    public long DraftCreates;
    public long DraftSends;
    public long UploadSessions;
    public long UploadSlices;
    public long UploadBytes;
    public long RequestBytes;
    public long Throttled;
    public long Other;
    public long Delivered => Interlocked.Read(ref SendMailCalls) + Interlocked.Read(ref DraftSends);

    public FakeGraphHandler(int latencyMs, double bandwidthMbitPerSec, double throttleRate, int retryAfterSeconds)
    {
        _latencyMs = latencyMs;
        _bandwidthMbitPerSec = bandwidthMbitPerSec;
        _throttleRate = throttleRate;
        _retryAfterSeconds = retryAfterSeconds;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        long bodyBytes = 0;
        if (request.Content is not null)
        {
            // Read the body like a server would, so serialisation cost is paid in full.
            var stream = await request.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buffer, ct)) > 0) bodyBytes += n;
        }
        Interlocked.Add(ref RequestBytes, bodyBytes);

        var delay = _latencyMs;
        if (_bandwidthMbitPerSec > 0 && bodyBytes > 0)
            delay += (int)(bodyBytes * 8 / (_bandwidthMbitPerSec * 1_000_000) * 1000);
        if (delay > 0) await Task.Delay(delay, ct);

        var path = request.RequestUri!.AbsolutePath;
        var method = request.Method.Method;

        if (method == "PUT" && path.StartsWith("/upload/", StringComparison.Ordinal))
            return UploadSlice(request, bodyBytes);

        // Throttling is applied to the mailbox writes that start a delivery.
        var isDeliveryStart = method == "POST" && (path.EndsWith("/sendMail", StringComparison.Ordinal)
                                                   || MessagesCollection().IsMatch(path));
        if (isDeliveryStart && _throttleRate > 0 && NextDouble() < _throttleRate)
        {
            Interlocked.Increment(ref Throttled);
            var r = Json(HttpStatusCode.TooManyRequests,
                "{\"error\":{\"code\":\"ApplicationThrottled\",\"message\":\"Application is over its MailboxConcurrency limit.\"}}");
            r.Headers.TryAddWithoutValidation("Retry-After", _retryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return r;
        }

        if (method == "POST" && path.EndsWith("/sendMail", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref SendMailCalls);
            return new HttpResponseMessage(HttpStatusCode.Accepted) { RequestMessage = request };
        }
        if (method == "POST" && MessagesCollection().IsMatch(path))
        {
            Interlocked.Increment(ref DraftCreates);
            return Json(HttpStatusCode.Created, $"{{\"id\":\"draft-{Guid.NewGuid():N}\"}}");
        }
        if (method == "POST" && path.EndsWith("/createUploadSession", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref UploadSessions);
            var exp = DateTimeOffset.UtcNow.AddHours(1).ToString("o");
            return Json(HttpStatusCode.Created,
                $"{{\"uploadUrl\":\"https://graph.fake/upload/{Guid.NewGuid():N}\",\"expirationDateTime\":\"{exp}\",\"nextExpectedRanges\":[\"0-\"]}}");
        }
        if (method == "POST" && path.EndsWith("/send", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref DraftSends);
            return new HttpResponseMessage(HttpStatusCode.Accepted) { RequestMessage = request };
        }
        if (method == "DELETE")
            return new HttpResponseMessage(HttpStatusCode.NoContent) { RequestMessage = request };

        Interlocked.Increment(ref Other);
        return Json(HttpStatusCode.OK, "{\"value\":[]}");
    }

    private HttpResponseMessage UploadSlice(HttpRequestMessage request, long bodyBytes)
    {
        Interlocked.Increment(ref UploadSlices);
        Interlocked.Add(ref UploadBytes, bodyBytes);
        var range = request.Content?.Headers.ContentRange;
        if (range is { To: { } to, Length: { } total } && to + 1 < total)
        {
            var exp = DateTimeOffset.UtcNow.AddHours(1).ToString("o");
            return Json(HttpStatusCode.OK,
                $"{{\"expirationDateTime\":\"{exp}\",\"nextExpectedRanges\":[\"{to + 1}-\"]}}");
        }
        var created = Json(HttpStatusCode.Created, "{}");
        created.Headers.Location = new Uri("https://graph.microsoft.com/v1.0/attachments/x");
        return created;
    }

    private double NextDouble()
    {
        lock (_randomLock) return _random.NextDouble();
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    [GeneratedRegex(@"/users/[^/]+/messages$")]
    private static partial Regex MessagesCollection();
}
