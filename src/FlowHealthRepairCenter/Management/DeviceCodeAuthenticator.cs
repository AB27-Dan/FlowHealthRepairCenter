using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FlowHealthRepairCenter.Management
{
    /// <summary>What the user must enter at the verification page.</summary>
    public sealed class DeviceCodeInfo
    {
        public string UserCode { get; set; }
        public string VerificationUri { get; set; }
        public string Message { get; set; }
        public DateTime ExpiresOnUtc { get; set; }
    }

    public sealed class NotSignedInException : Exception
    {
        public NotSignedInException()
            : base("Sign in to Power Platform first (toolbar: Sign in).")
        {
        }
    }

    /// <summary>
    /// OAuth 2.0 device authorization grant against Microsoft Entra ID, without extra assemblies.
    /// Tokens live in memory only and are discarded on sign-out, on a connection change, or when
    /// the tool closes. They are never written to disk, settings, logs or reports.
    /// </summary>
    public sealed class DeviceCodeAuthenticator : ITokenProvider, IDisposable
    {
        private const string DeviceCodeGrant = "urn:ietf:params:oauth:grant-type:device_code";
        private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(3);

        private readonly string _clientId;
        private readonly string _authority;
        private readonly HttpClient _http;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly object _sync = new object();
        private readonly Dictionary<string, CachedToken> _tokens = new Dictionary<string, CachedToken>(StringComparer.OrdinalIgnoreCase);
        private string _refreshToken;

        public DeviceCodeAuthenticator(string clientId, string tenant, HttpMessageHandler handler = null, Func<TimeSpan, CancellationToken, Task> delay = null)
        {
            if (string.IsNullOrWhiteSpace(clientId))
            {
                throw new ArgumentException("A client (application) id is required. Set it in Settings.", "clientId");
            }

            _clientId = clientId.Trim();
            _authority = "https://login.microsoftonline.com/" + Uri.EscapeDataString(string.IsNullOrWhiteSpace(tenant) ? "organizations" : tenant.Trim());
            _http = handler != null ? new HttpClient(handler) : new HttpClient();
            _delay = delay ?? ((wait, token) => Task.Delay(wait, token));
        }

        public bool IsSignedIn
        {
            get { lock (_sync) { return _refreshToken != null; } }
        }

        /// <summary>User principal name of the signed-in account, read from the token claims.</summary>
        public string Account { get; private set; }

        /// <summary>
        /// Runs the device code flow. <paramref name="onCode"/> receives the code to show the user.
        /// Blocks until the user finishes, declines, the code expires, or the operation is cancelled.
        /// </summary>
        public void SignIn(string resource, Action<DeviceCodeInfo> onCode, CancellationToken cancellationToken)
        {
            var scope = ScopeFor(resource) + " offline_access";
            var codeResponse = Post("/oauth2/v2.0/devicecode", new Dictionary<string, string>
            {
                { "client_id", _clientId },
                { "scope", scope }
            }, cancellationToken);

            var info = ParseDeviceCode(codeResponse);
            if (onCode != null)
            {
                onCode(info);
            }

            var interval = TimeSpan.FromSeconds(Math.Max(1, (int?)codeResponse["interval"] ?? 5));
            var deviceCode = (string)codeResponse["device_code"];

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (DateTime.UtcNow > info.ExpiresOnUtc)
                {
                    throw new InvalidOperationException("The sign-in code expired. Start sign-in again.");
                }

                _delay(interval, cancellationToken).GetAwaiter().GetResult();

                var token = Post("/oauth2/v2.0/token", new Dictionary<string, string>
                {
                    { "grant_type", DeviceCodeGrant },
                    { "client_id", _clientId },
                    { "device_code", deviceCode }
                }, cancellationToken);

                var error = (string)token["error"];
                if (error == null)
                {
                    StoreToken(resource, token);
                    return;
                }

                switch (error)
                {
                    case "authorization_pending":
                        continue;
                    case "slow_down":
                        interval = interval + TimeSpan.FromSeconds(5);
                        continue;
                    case "authorization_declined":
                        throw new InvalidOperationException("Sign-in was declined.");
                    case "expired_token":
                        throw new InvalidOperationException("The sign-in code expired. Start sign-in again.");
                    default:
                        throw new InvalidOperationException("Sign-in failed: " + ((string)token["error_description"] ?? error));
                }
            }
        }

        public string GetAccessToken(string resource, CancellationToken cancellationToken)
        {
            string refreshToken;
            lock (_sync)
            {
                CachedToken cached;
                if (_tokens.TryGetValue(resource, out cached) && cached.ExpiresOnUtc - RefreshMargin > DateTime.UtcNow)
                {
                    return cached.AccessToken;
                }

                refreshToken = _refreshToken;
            }

            if (refreshToken == null)
            {
                throw new NotSignedInException();
            }

            // A refresh token from Entra ID can be redeemed for other resources the app may access.
            var response = Post("/oauth2/v2.0/token", new Dictionary<string, string>
            {
                { "grant_type", "refresh_token" },
                { "client_id", _clientId },
                { "refresh_token", refreshToken },
                { "scope", ScopeFor(resource) + " offline_access" }
            }, cancellationToken);

            if (response["error"] != null)
            {
                var error = (string)response["error"];
                if (error == "invalid_grant" || error == "interaction_required")
                {
                    SignOut();
                    throw new NotSignedInException();
                }

                throw new InvalidOperationException("Could not get a token for " + resource + ": " + ((string)response["error_description"] ?? error));
            }

            return StoreToken(resource, response);
        }

        public void SignOut()
        {
            lock (_sync)
            {
                _tokens.Clear();
                _refreshToken = null;
                Account = null;
            }
        }

        public void Dispose()
        {
            SignOut();
            _http.Dispose();
        }

        /// <summary>"https://service.powerapps.com/" -> "https://service.powerapps.com//.default" (v1 resource scope form).</summary>
        internal static string ScopeFor(string resource)
        {
            if (string.IsNullOrWhiteSpace(resource))
            {
                throw new ArgumentException("resource");
            }

            var value = resource.Trim();
            return (value.EndsWith("/", StringComparison.Ordinal) ? value : value + "/") + "/.default";
        }

        internal static DeviceCodeInfo ParseDeviceCode(JObject response)
        {
            if (response["error"] != null)
            {
                throw new InvalidOperationException("Sign-in could not start: " + ((string)response["error_description"] ?? (string)response["error"]));
            }

            var expiresIn = (int?)response["expires_in"] ?? 900;
            return new DeviceCodeInfo
            {
                UserCode = (string)response["user_code"],
                VerificationUri = (string)response["verification_uri"] ?? (string)response["verification_url"] ?? "https://microsoft.com/devicelogin",
                Message = (string)response["message"],
                ExpiresOnUtc = DateTime.UtcNow.AddSeconds(expiresIn)
            };
        }

        /// <summary>Reads a display name (upn) from the token payload. Only claims are decoded; nothing is validated or stored.</summary>
        internal static string ReadAccount(string accessToken)
        {
            try
            {
                var parts = (accessToken ?? string.Empty).Split('.');
                if (parts.Length < 2)
                {
                    return null;
                }

                var payload = parts[1].Replace('-', '+').Replace('_', '/');
                payload = payload.PadRight(payload.Length + ((4 - payload.Length % 4) % 4), '=');
                var claims = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
                return (string)claims["upn"] ?? (string)claims["preferred_username"] ?? (string)claims["unique_name"] ?? (string)claims["name"];
            }
            catch (Exception ex) when (ex is FormatException || ex is JsonException || ex is ArgumentException)
            {
                return null;
            }
        }

        private string StoreToken(string resource, JObject response)
        {
            var accessToken = (string)response["access_token"];
            if (string.IsNullOrEmpty(accessToken))
            {
                throw new InvalidOperationException("The sign-in response did not contain an access token.");
            }

            var expiresIn = (int?)response["expires_in"] ?? 3600;
            lock (_sync)
            {
                _tokens[resource] = new CachedToken { AccessToken = accessToken, ExpiresOnUtc = DateTime.UtcNow.AddSeconds(expiresIn) };
                var refresh = (string)response["refresh_token"];
                if (!string.IsNullOrEmpty(refresh))
                {
                    _refreshToken = refresh;
                }
                Account = ReadAccount(accessToken) ?? Account;
            }

            return accessToken;
        }

        private JObject Post(string path, Dictionary<string, string> form, CancellationToken cancellationToken)
        {
            using (var content = new FormUrlEncodedContent(form))
            using (var response = _http.PostAsync(_authority + path, content, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult())
            {
                var body = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
                try
                {
                    return JObject.Parse(body);
                }
                catch (JsonException)
                {
                    throw new InvalidOperationException(string.Format("Sign-in service returned HTTP {0} without a JSON body.", (int)response.StatusCode));
                }
            }
        }

        private sealed class CachedToken
        {
            public string AccessToken { get; set; }
            public DateTime ExpiresOnUtc { get; set; }
        }
    }
}
