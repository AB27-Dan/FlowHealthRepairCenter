using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FlowHealthRepairCenter.Management
{
    /// <summary>Supplies bearer tokens for a resource (audience), e.g. "https://service.powerapps.com/".</summary>
    public interface ITokenProvider
    {
        string GetAccessToken(string resource, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Error from a Power Platform management API. The message never contains the token or headers.
    /// </summary>
    public sealed class ManagementApiException : Exception
    {
        public ManagementApiException(HttpStatusCode? statusCode, string errorCode, string message, Exception inner = null)
            : base(message, inner)
        {
            StatusCode = statusCode;
            ErrorCode = errorCode;
        }

        public HttpStatusCode? StatusCode { get; private set; }
        public string ErrorCode { get; private set; }
    }

    /// <summary>
    /// Small read-only HTTP client for the management APIs: bearer token, JSON, and retries for
    /// throttling (429, honouring Retry-After) and transient 5xx/network errors.
    /// Only GET is offered, so every retried request is idempotent.
    /// </summary>
    public sealed class PowerPlatformHttpClient : IDisposable
    {
        public const int MaxAttempts = 4;
        private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(60);

        private readonly HttpClient _http;
        private readonly ITokenProvider _tokens;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;

        public PowerPlatformHttpClient(ITokenProvider tokens, HttpMessageHandler handler = null, Func<TimeSpan, CancellationToken, Task> delay = null)
        {
            if (tokens == null)
            {
                throw new ArgumentNullException("tokens");
            }

            _tokens = tokens;
            _http = handler != null ? new HttpClient(handler) : new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(100);
            _delay = delay ?? ((wait, token) => Task.Delay(wait, token));
        }

        /// <summary>Synchronous wrapper; call only from a background thread (XrmToolBox WorkAsync).</summary>
        public JObject GetJson(string resource, string url, CancellationToken cancellationToken)
        {
            return GetJsonAsync(resource, url, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
        }

        public async Task<JObject> GetJsonAsync(string resource, string url, CancellationToken cancellationToken)
        {
            for (var attempt = 1; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var token = _tokens.GetAccessToken(resource, cancellationToken);
                HttpResponseMessage response;

                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                    try
                    {
                        response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                    }
                    catch (HttpRequestException ex)
                    {
                        if (attempt >= MaxAttempts)
                        {
                            throw new ManagementApiException(null, "NetworkError", "Could not reach " + SafeHost(url) + ": " + ex.Message, ex);
                        }

                        await _delay(Backoff(attempt, null), cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                }

                using (response)
                {
                    var body = response.Content != null
                        ? await response.Content.ReadAsStringAsync().ConfigureAwait(false)
                        : string.Empty;

                    if (response.IsSuccessStatusCode)
                    {
                        if (string.IsNullOrWhiteSpace(body))
                        {
                            return new JObject();
                        }

                        try
                        {
                            return JObject.Parse(body);
                        }
                        catch (JsonException ex)
                        {
                            throw new ManagementApiException(response.StatusCode, "InvalidResponse", "The API returned a response that is not JSON.", ex);
                        }
                    }

                    if (IsTransient(response.StatusCode) && attempt < MaxAttempts)
                    {
                        await _delay(Backoff(attempt, RetryAfter(response)), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    string code;
                    string message;
                    ReadError(body, out code, out message);
                    throw new ManagementApiException(
                        response.StatusCode,
                        code,
                        string.Format(CultureInfo.InvariantCulture, "{0} returned {1} ({2}): {3}", SafeHost(url), (int)response.StatusCode, code ?? response.ReasonPhrase, message ?? "no details"));
                }
            }
        }

        public void Dispose()
        {
            _http.Dispose();
        }

        internal static bool IsTransient(HttpStatusCode status)
        {
            var code = (int)status;
            return code == 429 || code == 500 || code == 502 || code == 503 || code == 504;
        }

        internal static TimeSpan Backoff(int attempt, TimeSpan? retryAfter)
        {
            var delay = retryAfter ?? TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
            if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
            return delay > MaxDelay ? MaxDelay : delay;
        }

        private static TimeSpan? RetryAfter(HttpResponseMessage response)
        {
            var header = response.Headers.RetryAfter;
            if (header == null)
            {
                return null;
            }

            if (header.Delta.HasValue)
            {
                return header.Delta.Value;
            }

            if (header.Date.HasValue)
            {
                return header.Date.Value - DateTimeOffset.UtcNow;
            }

            return null;
        }

        internal static void ReadError(string body, out string code, out string message)
        {
            code = null;
            message = null;
            if (string.IsNullOrWhiteSpace(body))
            {
                return;
            }

            try
            {
                var json = JObject.Parse(body);
                var error = json["error"] as JObject;
                if (error != null)
                {
                    code = (string)error["code"];
                    message = (string)error["message"];
                }
            }
            catch (JsonException)
            {
                // Not JSON: keep the HTTP status only. The raw body is not echoed (it can be large or HTML).
            }
        }

        private static string SafeHost(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) ? uri.Host : "the API";
        }
    }
}
