using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Kiota.Abstractions;

namespace GraphMailer.Service.Services;

/// <summary>
/// Reads Graph errors and sorts them into what the delivery path and the queue do next:
/// permanent (NDR), throttled (retry at Retry-After), an optional extra rejected (retry
/// without it), or a mailbox that cannot send (relay). Pure functions, no Graph calls.
/// </summary>
internal static class GraphErrorClassifier
{
    /// <summary>
    /// Graph rejections that mean "the message is fine, one of the optional fidelity
    /// extras is not": too many custom internet headers, or a <c>Sender</c> the mailbox
    /// is not allowed to send as. Both are recoverable by dropping the extras.
    /// </summary>
    internal static bool IsOptionalPropertyRejection(string? code) =>
        code is not null
        && (code.Equals("InvalidInternetMessageHeaderCollection", StringComparison.OrdinalIgnoreCase)
            || IsSendAsRejection(code));

    /// <summary>
    /// Graph refused the From we asked for. On the direct path that is one of the optional
    /// fidelity extras; on the relay path it means the relay mailbox lacks SendAs on the
    /// sender object, which only an Exchange admin can fix.
    /// </summary>
    internal static bool IsSendAsRejection(string? code) =>
        code is not null
        && (code.Equals("ErrorSendAsDenied", StringComparison.OrdinalIgnoreCase)
            || code.Equals("ErrorInvalidSender", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The sender key does not resolve to an Exchange Online mailbox. Distribution groups,
    /// mail-enabled public folders and mail users all land here — they are valid tenant
    /// recipients but own no mailbox, so sendMail can never address them directly.
    /// Recoverable by relaying through a mailbox that holds SendAs on them.
    /// </summary>
    internal static bool IsMailboxUnavailable(int status, string? code) =>
        (code is not null
         && (code.Equals("MailboxNotEnabledForRESTAPI", StringComparison.OrdinalIgnoreCase)
             || code.Equals("MailboxNotSupportedForRESTAPI", StringComparison.OrdinalIgnoreCase)
             || code.Equals("ErrorInvalidUser", StringComparison.OrdinalIgnoreCase)
             || code.Equals("ErrorNonExistentMailbox", StringComparison.OrdinalIgnoreCase)
             || code.Equals("ResourceNotFound", StringComparison.OrdinalIgnoreCase)
             || code.Equals("Request_ResourceNotFound", StringComparison.OrdinalIgnoreCase)))
        || status == 404;

    /// <summary>Graph refused the request as too large (413 or ErrorMessageSizeExceeded).</summary>
    internal static bool IsRequestTooLarge(ODataError ex) =>
        ex.ResponseStatusCode == 413
        || (ex.Error?.Code?.Equals("ErrorMessageSizeExceeded", StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>
    /// Classifies a Graph rejection as permanent (retrying the same message can never
    /// succeed) or transient. Conservative by design: only unambiguous cases are
    /// permanent — auth/permission problems (401/403) stay transient because an
    /// operator can fix them within the retry window.
    /// </summary>
    internal static bool IsPermanentRejection(int status, string code)
    {
        // Error codes that are message-permanent regardless of the HTTP status.
        if (code.Equals("ErrorInvalidRecipients", StringComparison.OrdinalIgnoreCase)
            || code.Equals("ErrorRecipientLimitExceeded", StringComparison.OrdinalIgnoreCase)
            || code.Equals("ErrorMessageSizeExceeded", StringComparison.OrdinalIgnoreCase)
            || code.Equals("MailboxNotEnabledForRESTAPI", StringComparison.OrdinalIgnoreCase)
            || code.Equals("ErrorInvalidUser", StringComparison.OrdinalIgnoreCase))
            return true;

        // Never permanent: these are recoverable by resending without the optional
        // fidelity extras (see DeliverWithFallbacksAsync). Reaching the classifier at all
        // means even the stripped-down retry failed — treat it as transient so the message
        // keeps its retry window instead of being NDR'd over a header.
        if (IsOptionalPropertyRejection(code))
            return false;

        // 400 Bad Request: the request itself is malformed for Graph — resending the
        //     identical payload cannot succeed.
        // 404 Not Found:   the sender mailbox/user does not exist.
        // 413 Payload Too Large: exceeds Graph's hard 4 MB request cap.
        return status is 400 or 404 or 413;
    }

    /// <summary>
    /// Classifies a Graph rejection as "the mailbox is overloaded right now" — not a problem
    /// with the message. 429 is Graph's own throttling; 503/504 are what Exchange Online answers
    /// when a mailbox runs out of its concurrency budget (e.g. <c>ErrorDirectoryConcurrencyLimit</c>,
    /// <c>CommandConcurrencyLimitReached</c> — typically because other clients hammer the same
    /// mailbox) or the backend times out. The codes are listed as well because Exchange does not
    /// always pair them with the same status.
    /// </summary>
    internal static bool IsThrottlingRejection(int status, string code) =>
        status is 503 or 504 || IsRateLimitRejection(status, code);

    /// <summary>
    /// The part of <see cref="IsThrottlingRejection"/> that is actual rate limiting: Graph's 429 or
    /// a named Exchange concurrency/throttling code. A 503/504 without such a code — e.g.
    /// <c>MailboxInfoStale</c> — means the mailbox or backend is briefly unavailable, which says
    /// nothing about load and must not be reported as throttling.
    /// </summary>
    internal static bool IsRateLimitRejection(int status, string code) =>
        status == 429
        || code.Equals("ErrorDirectoryConcurrencyLimit", StringComparison.OrdinalIgnoreCase)
        || code.Equals("CommandConcurrencyLimitReached", StringComparison.OrdinalIgnoreCase)
        || code.Equals("ApplicationThrottled", StringComparison.OrdinalIgnoreCase)
        || code.Equals("MailboxConcurrency", StringComparison.OrdinalIgnoreCase)
        || code.Equals("ErrorServerBusy", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The wait a <c>Retry-After</c> header asks for, in either RFC 9110 form: delay-seconds
    /// (<c>5</c>) or an HTTP date. A date is measured against the server's own <c>Date</c> header
    /// when it sent one, so a skewed local clock does not stretch or cut the wait; a date already
    /// past means "now". Returns null when there is no header or it cannot be read.
    /// </summary>
    internal static TimeSpan? ParseRetryAfter(string? retryAfter, string? serverDate, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(retryAfter))
            return null;

        // Header() joins repeated values with " | " — the first one is what the server meant.
        var value = retryAfter.Split('|')[0].Trim();
        if (!System.Net.Http.Headers.RetryConditionHeaderValue.TryParse(value, out var parsed))
            return null;

        if (parsed.Delta is { } delta)
            return delta;

        if (parsed.Date is not { } date)
            return null;

        var reference = DateTimeOffset.TryParseExact(serverDate, "r",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var serverNow)
            ? serverNow
            : now;
        var wait = date - reference;
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    /// <summary>
    /// The structured fields of a Graph error response, plus the response headers that matter for
    /// diagnosing throttling: <c>Retry-After</c> (did Exchange ask for a specific back-off?), the
    /// echoed <c>client-request-id</c> (our queue id, see <see cref="ClientRequestId"/>), the server
    /// <c>Date</c>, and <c>x-ms-ags-diagnostic</c> (serving datacenter / scale unit / role instance —
    /// what Microsoft support needs to locate the request in the Exchange backend).
    /// </summary>
    internal readonly record struct ApiFailure(
        int Status, string Code, string Message, string RequestId,
        string? RetryAfter = null, string? ClientRequestId = null, string? ServerDate = null,
        string? AgsDiagnostic = null)
    {
        /// <summary>The headers present, as one log-friendly string; <c>-</c> when none came back.</summary>
        public string DescribeHeaders()
        {
            var parts = new List<string>(4);
            if (RetryAfter is not null) parts.Add($"Retry-After={RetryAfter}");
            if (ClientRequestId is not null) parts.Add($"client-request-id={ClientRequestId}");
            if (ServerDate is not null) parts.Add($"Date={ServerDate}");
            if (AgsDiagnostic is not null) parts.Add($"x-ms-ags-diagnostic={AgsDiagnostic}");
            return parts.Count == 0 ? "-" : string.Join(", ", parts);
        }
    }

    /// <summary>
    /// Reads status, error code, message, request id and the diagnostic response headers from a
    /// failed Graph call, whichever shape it arrives in:
    ///   - <see cref="ODataError"/> — the SDK mapped the error body;
    ///   - <see cref="AggregateException"/> of <see cref="ApiException"/>s — the retry handler
    ///     gave up ("Too many retries performed") and throws before any error mapping, with the
    ///     raw JSON body only inside each inner exception's message. The last attempt wins;
    ///   - a plain <see cref="ApiException"/> without a mapped body.
    /// Returns false for anything that is not an HTTP-level Graph failure (network, auth, …).
    /// </summary>
    internal static bool TryReadApiFailure(Exception ex, out ApiFailure failure)
    {
        switch (ex)
        {
            case ODataError odata:
                failure = WithHeaders(new ApiFailure(
                    odata.ResponseStatusCode,
                    odata.Error?.Code ?? "UnknownError",
                    odata.Error?.Message ?? odata.Message,
                    odata.Error?.InnerError?.RequestId ?? Header(odata, "request-id") ?? "n/a"), odata);
                return true;

            case AggregateException aggregate
                when aggregate.InnerExceptions.OfType<ApiException>().LastOrDefault() is { } last:
                return TryReadApiFailure(last, out failure);

            case ApiException api:
                failure = WithHeaders(ReadRawApiException(api), api);
                return true;

            default:
                failure = default;
                return false;
        }
    }

    private static ApiFailure WithHeaders(ApiFailure failure, ApiException api) => failure with
    {
        RetryAfter = Header(api, "Retry-After"),
        ClientRequestId = Header(api, "client-request-id"),
        ServerDate = Header(api, "Date"),
        AgsDiagnostic = Header(api, "x-ms-ags-diagnostic"),
    };

    // The retry handler's inner exceptions read "HTTP request failed with status code: <Name>.<body>"
    // where <body> is Graph's JSON error document (or empty).
    private static ApiFailure ReadRawApiException(ApiException api)
    {
        var status = api.ResponseStatusCode;
        if (status == 0)
        {
            var match = System.Text.RegularExpressions.Regex.Match(api.Message, @"status code: (\w+)");
            if (match.Success && Enum.TryParse<System.Net.HttpStatusCode>(match.Groups[1].Value, out var parsed))
                status = (int)parsed;
        }

        string? code = null, message = null, requestId = null;
        var bodyStart = api.Message.IndexOf('{');
        if (bodyStart >= 0)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(api.Message[bodyStart..]);
                if (doc.RootElement.TryGetProperty("error", out var error))
                {
                    code = StringProperty(error, "code");
                    message = StringProperty(error, "message");
                    if (error.TryGetProperty("innerError", out var inner))
                        requestId = StringProperty(inner, "request-id");
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // Not a JSON body — fall back to the status line below.
            }
        }

        return new ApiFailure(
            status,
            string.IsNullOrEmpty(code) ? "UnknownError" : code,
            message ?? (bodyStart >= 0 ? api.Message[..bodyStart] : api.Message),
            requestId ?? Header(api, "request-id") ?? "n/a");

        static string? StringProperty(System.Text.Json.JsonElement e, string name) =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object
            && e.TryGetProperty(name, out var p) && p.ValueKind == System.Text.Json.JsonValueKind.String
                ? p.GetString()
                : null;
    }

    // Header names are case-insensitive; Kiota's dictionary does not guarantee that. Multiple
    // values (rare) are joined so nothing the server sent is dropped.
    private static string? Header(ApiException api, string name)
    {
        var values = api.ResponseHeaders?
            .FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Value?.Where(v => !string.IsNullOrEmpty(v)).ToList();
        return values is { Count: > 0 } ? string.Join(" | ", values) : null;
    }
}
