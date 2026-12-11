using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using log4net;

namespace ACE.Server.Managers
{
    /// <summary>What Claude answered: the text of its answer, why it stopped, and what it cost.</summary>
    public sealed class ClaudeAnswer
    {
        public string Text { get; set; } = "";
        /// <summary>end_turn, max_tokens, refusal, model_context_window_exceeded ...</summary>
        public string StopReason { get; set; }
        public string Model { get; set; }
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public string RequestId { get; set; }
    }

    /// <summary>The Claude API said no or couldn't be reached. The message is plain words for the portal and never holds the key.</summary>
    public sealed class ClaudeApiException : Exception
    {
        public int Status { get; }
        public bool Retryable { get; }
        public TimeSpan? RetryAfter { get; }

        public ClaudeApiException(string message, int status = 0, bool retryable = false, TimeSpan? retryAfter = null, Exception inner = null)
            : base(message, inner)
        {
            Status = status;
            Retryable = retryable;
            RetryAfter = retryAfter;
        }
    }

    /// <summary>
    /// The Claude Messages API over HTTPS, without an SDK (owner 2026-12-11, for Player Reports). The answer is streamed so a
    /// long one never sits on an idle connection, and a request is tried up to three times on the errors Anthropic says are
    /// worth retrying (408, 409, 429, 5xx, 529 overloaded, a dropped connection), honouring x-should-retry and retry-after (a
    /// retry-after longer than a minute ends the tries instead of being cut short).
    /// </summary>
    public static class ClaudeApiClient
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(ClaudeApiClient));

        public const string Endpoint = "https://api.anthropic.com/v1/messages";
        public const string ApiVersion = "2026-10-21";

        private const int MaxAttempts = 3;
        private static readonly TimeSpan AttemptTimeout = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(60);

        // one client for the server's life; each attempt's own token limits it (HttpClient.Timeout wouldn't cover reading the stream)
        private static readonly HttpClient Http = new(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(30),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        /// <summary>Sends a Messages request (<paramref name="body"/>; "stream" is set here) and returns the text of the answer.</summary>
        public static async Task<ClaudeAnswer> SendAsync(string apiKey, JsonObject body, CancellationToken cancel)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new ClaudeApiException("No Anthropic API key is set.");

            body["stream"] = true;
            var json = body.ToJsonString();

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await SendOnceAsync(apiKey.Trim(), json, cancel).ConfigureAwait(false);
                }
                catch (ClaudeApiException ex) when (!cancel.IsCancellationRequested && RetryDelay(ex, attempt) is TimeSpan wait)
                {
                    log.Warn($"[PlayerReports] Claude API try {attempt} of {MaxAttempts} failed ({ex.Message}); trying again in {wait.TotalSeconds:0} s.");
                    await Task.Delay(wait, cancel).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// How long to wait before trying <paramref name="attempt"/> again; null = don't. Never sooner than the API's retry-after:
        /// when that is longer than MaxRetryWait the error is returned instead (the report fails, saying how long to wait).
        /// </summary>
        internal static TimeSpan? RetryDelay(ClaudeApiException ex, int attempt)
        {
            if (ex == null || !ex.Retryable || attempt >= MaxAttempts)
                return null;
            if (ex.RetryAfter is TimeSpan hint)
                return hint <= MaxRetryWait ? hint : null;
            return Backoff(attempt);
        }

        /// <summary>2, 6, 18 seconds ...</summary>
        private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(30, 2 * Math.Pow(3, attempt - 1)));

        private static async Task<ClaudeAnswer> SendOnceAsync(string apiKey, string json, CancellationToken cancel)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(AttemptTimeout);
            var token = timeout.Token;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
                request.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                var requestId = HeaderValue(response, "request-id");
                if (!response.IsSuccessStatusCode)
                {
                    var errorBody = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    throw ErrorFor(response, errorBody, requestId);
                }

                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var answer = await ReadStreamAsync(reader, token).ConfigureAwait(false);
                answer.RequestId = requestId;
                return answer;
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new ClaudeApiException($"The Claude API didn't finish within {AttemptTimeout.TotalMinutes:0} minutes.", retryable: true);
            }
            catch (HttpRequestException ex)
            {
                throw new ClaudeApiException($"Couldn't reach the Claude API: {ex.Message}", retryable: true, inner: ex);
            }
            catch (IOException ex)
            {
                throw new ClaudeApiException($"The connection to the Claude API dropped: {ex.Message}", retryable: true, inner: ex);
            }
        }

        /// <summary>
        /// Reads a streamed answer's server-sent events (message_start, content_block_start/delta/stop, message_delta, message_stop,
        /// ping, error). Only text blocks are kept; thinking blocks are skipped, and event types added later are ignored.
        /// </summary>
        internal static async Task<ClaudeAnswer> ReadStreamAsync(TextReader reader, CancellationToken token)
        {
            var answer = new ClaudeAnswer();
            var text = new StringBuilder();
            var textBlocks = new HashSet<int>();
            var data = new StringBuilder();
            var finished = false;

            while (true)
            {
                var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(line))
                {
                    // a blank line ends an event; the end of the stream ends the last one
                    if (data.Length > 0)
                    {
                        try
                        {
                            finished = HandleEvent(data.ToString(), answer, text, textBlocks);
                        }
                        catch (JsonException ex)
                        {
                            throw new ClaudeApiException($"The Claude API sent something unreadable: {ex.Message}", retryable: true, inner: ex);
                        }

                        data.Clear();
                        if (finished)
                            break;   // message_stop: the answer is complete, whatever the connection does next
                    }

                    if (line == null)
                        break;
                    continue;
                }

                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (data.Length > 0)
                        data.Append('\n');
                    data.Append(line.Length > 5 && line[5] == ' ' ? line.Substring(6) : line.Substring(5));
                }
                // "event:" lines name the event, which its data's "type" repeats; ":" lines are comments
            }

            if (!finished)
                throw new ClaudeApiException("The Claude API's answer stopped part way.", retryable: true);

            answer.Text = text.ToString();
            return answer;
        }

        /// <returns>True at message_stop.</returns>
        private static bool HandleEvent(string data, ClaudeAnswer answer, StringBuilder text, HashSet<int> textBlocks)
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            switch (Str(root, "type"))
            {
                case "message_start":
                {
                    if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
                    {
                        answer.Model = Str(message, "model") ?? answer.Model;
                        if (message.TryGetProperty("usage", out var startUsage))
                            ReadUsage(startUsage, answer);
                    }
                    return false;
                }
                case "content_block_start":
                {
                    if (root.TryGetProperty("content_block", out var block) && Str(block, "type") == "text")
                    {
                        textBlocks.Add(Int(root, "index"));
                        text.Append(Str(block, "text"));
                    }
                    return false;
                }
                case "content_block_delta":
                {
                    if (textBlocks.Contains(Int(root, "index")) && root.TryGetProperty("delta", out var delta) &&
                        Str(delta, "type") == "text_delta")
                        text.Append(Str(delta, "text"));
                    return false;
                }
                case "message_delta":
                {
                    if (root.TryGetProperty("delta", out var messageDelta))
                        answer.StopReason = Str(messageDelta, "stop_reason") ?? answer.StopReason;
                    if (root.TryGetProperty("usage", out var deltaUsage))
                        ReadUsage(deltaUsage, answer);
                    return false;
                }
                case "message_stop":
                    return true;
                case "error":
                {
                    string type = null, message = null;
                    if (root.TryGetProperty("error", out var error))
                    {
                        type = Str(error, "type");
                        message = Str(error, "message");
                    }

                    throw new ClaudeApiException($"The Claude API stopped with an error: {message ?? type ?? "unknown"}.",
                        retryable: IsRetryableType(type));
                }
                default:
                    return false;   // ping, content_block_stop, and anything new
            }
        }

        private static void ReadUsage(JsonElement usage, ClaudeAnswer answer)
        {
            // running totals; input read from or written to the prompt cache is counted apart from input_tokens
            var input = Long(usage, "input_tokens") + Long(usage, "cache_creation_input_tokens") + Long(usage, "cache_read_input_tokens");
            answer.InputTokens = Math.Max(answer.InputTokens, input);
            answer.OutputTokens = Math.Max(answer.OutputTokens, Long(usage, "output_tokens"));
        }

        private static bool IsRetryableType(string type) =>
            type is "overloaded_error" or "api_error" or "rate_limit_error" or "timeout_error";

        private static ClaudeApiException ErrorFor(HttpResponseMessage response, string body, string requestId)
        {
            var status = (int)response.StatusCode;
            string message = null;
            try
            {
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error))
                    message = Str(error, "message");
            }
            catch (JsonException)
            {
                // not JSON (a proxy's error page): the status says enough
            }

            // Anthropic: follow x-should-retry when it is sent; otherwise retry 408, 409, 429 and 500 and above
            var shouldRetry = HeaderValue(response, "x-should-retry");
            var retryable = shouldRetry != null
                ? string.Equals(shouldRetry, "true", StringComparison.OrdinalIgnoreCase)
                : status == 408 || status == 409 || status == 429 || status >= 500;

            var detail = string.IsNullOrWhiteSpace(message) ? $"HTTP {status}" : PlayerReportBuilder.Cut(message.Trim(), 300);
            var text = status switch
            {
                401 => "The Anthropic API key was refused (401). Check Anthropic.ApiKey in Config.js (or ANTHROPIC_API_KEY), then restart the server.",
                403 => $"The Anthropic API key isn't allowed to do this (403): {detail}",
                404 => $"The Claude API doesn't know that (404), most likely the model name under Settings: {detail}",
                429 => $"The Claude API is rate limiting this key, or its spend limit was reached (429): {detail}",
                529 => "The Claude API is overloaded right now (529).",
                >= 500 => $"The Claude API had a problem ({status}): {detail}",
                _ => $"The Claude API refused the request ({status}): {detail}",
            };
            var retryAfter = RetryAfterOf(response);
            if (retryable && retryAfter > MaxRetryWait)
                text += $" It asks to wait {Math.Ceiling(retryAfter.Value.TotalMinutes):0} minute(s) before trying again.";
            if (!string.IsNullOrEmpty(requestId))
                text += $" (request {requestId})";

            return new ClaudeApiException(text, status, retryable, retryAfter);
        }

        private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
        {
            var header = response.Headers.RetryAfter;
            TimeSpan? wait = null;
            if (header?.Delta is TimeSpan delta)
                wait = delta;
            else if (header?.Date is DateTimeOffset date)
                wait = date - DateTimeOffset.UtcNow;

            if (wait == null)
                return null;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;   // the full wait: RetryDelay decides whether to wait it
        }

        private static string HeaderValue(HttpResponseMessage response, string name) =>
            response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

        private static string Str(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static int Int(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out var number)
                ? number
                : -1;

        private static long Long(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out var number)
                ? number
                : 0;
    }
}
