using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Models;
using Newtonsoft.Json.Linq;

namespace FlowHealthRepairCenter.Management
{
    /// <summary>Source of connection statuses for the audit (implemented by <see cref="ConnectionHealthClient"/>).</summary>
    public interface IConnectionHealthSource
    {
        IReadOnlyList<ConnectionStatusInfo> GetConnections(string environmentId, bool adminScope, CancellationToken cancellationToken);
    }

    /// <summary>Reads connections (status only, never credentials) from the Power Apps API.</summary>
    public sealed class ConnectionHealthClient : IConnectionHealthSource
    {
        public const string Resource = "https://service.powerapps.com/";
        private const string BaseUrl = "https://api.powerapps.com";
        private const string ApiVersion = "2016-11-01";
        private const int MaxPages = 200;

        private readonly PowerPlatformHttpClient _http;

        public ConnectionHealthClient(PowerPlatformHttpClient http)
        {
            if (http == null) throw new ArgumentNullException("http");
            _http = http;
        }

        public IReadOnlyList<ConnectionStatusInfo> GetConnections(string environmentId, bool adminScope, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(environmentId))
            {
                throw new ArgumentException("The environment id is unknown. Set it in Settings.", "environmentId");
            }

            var url = BuildUrl(environmentId.Trim(), adminScope);
            var result = new List<ConnectionStatusInfo>();

            for (var page = 0; page < MaxPages && !string.IsNullOrEmpty(url); page++)
            {
                var json = _http.GetJson(Resource, url, cancellationToken);
                result.AddRange(ParseConnections(json));
                url = (string)json["nextLink"];
            }

            return result;
        }

        internal static string BuildUrl(string environmentId, bool adminScope)
        {
            var env = Uri.EscapeDataString(environmentId);
            return adminScope
                ? string.Format("{0}/providers/Microsoft.PowerApps/scopes/admin/environments/{1}/connections?api-version={2}", BaseUrl, env, ApiVersion)
                : string.Format("{0}/providers/Microsoft.PowerApps/connections?api-version={1}&$filter={2}", BaseUrl, ApiVersion, Uri.EscapeDataString("environment eq '" + environmentId + "'"));
        }

        internal static IEnumerable<ConnectionStatusInfo> ParseConnections(JObject json)
        {
            var items = json["value"] as JArray;
            if (items == null)
            {
                return Enumerable.Empty<ConnectionStatusInfo>();
            }

            return items.OfType<JObject>().Select(ParseConnection).Where(c => !string.IsNullOrEmpty(c.ConnectionName)).ToList();
        }

        internal static ConnectionStatusInfo ParseConnection(JObject item)
        {
            var properties = item["properties"] as JObject ?? new JObject();
            var info = new ConnectionStatusInfo
            {
                ConnectionName = Str(item["name"]),
                ApiName = ConnectionReferenceInfo.GetConnectorName(Str(properties["apiId"]) ?? Str(properties.SelectToken("api.id"))),
                DisplayName = Str(properties["displayName"]),
                CreatedBy = Str(properties.SelectToken("createdBy.userPrincipalName")) ?? Str(properties.SelectToken("createdBy.displayName")),
                CreatedTime = Date(properties["createdTime"])
            };

            var statuses = (properties["statuses"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            if (statuses.Count == 0)
            {
                info.State = ConnectionHealthState.NotChecked;
                info.StatusText = "No status reported";
                return info;
            }

            var error = statuses.FirstOrDefault(s => !string.Equals(Str(s["status"]), "Connected", StringComparison.OrdinalIgnoreCase));
            if (error == null)
            {
                info.State = ConnectionHealthState.Connected;
                info.StatusText = "Connected";
                return info;
            }

            info.State = ConnectionHealthState.Error;
            info.StatusText = Str(error["status"]) ?? "Error";
            info.ErrorCode = Str(error.SelectToken("error.code"));
            info.ErrorMessage = Str(error.SelectToken("error.message"));
            return info;
        }

        /// <summary>
        /// Copies connection statuses onto references. With admin scope a missing connection is
        /// "NotFound"; with user scope it is only "NotVisible" (it may exist but not be shared).
        /// </summary>
        public static void ApplyHealth(IEnumerable<ConnectionReferenceInfo> references, IEnumerable<ConnectionStatusInfo> connections, bool adminScope)
        {
            var byName = new Dictionary<string, ConnectionStatusInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var connection in connections ?? Enumerable.Empty<ConnectionStatusInfo>())
            {
                if (!byName.ContainsKey(connection.ConnectionName))
                {
                    byName.Add(connection.ConnectionName, connection);
                }
            }

            foreach (var reference in references)
            {
                if (!reference.IsBound)
                {
                    reference.HealthState = ConnectionHealthState.NotChecked;
                    reference.HealthDetail = "No connection bound";
                    continue;
                }

                ConnectionStatusInfo connection;
                if (byName.TryGetValue(reference.ConnectionId.Trim(), out connection))
                {
                    reference.HealthState = connection.State;
                    reference.HealthDetail = connection.State == ConnectionHealthState.Error
                        ? string.Format("{0}{1}", connection.ErrorCode != null ? connection.ErrorCode + ": " : string.Empty, connection.ErrorMessage ?? connection.StatusText)
                        : connection.StatusText;
                }
                else
                {
                    reference.HealthState = adminScope ? ConnectionHealthState.NotFound : ConnectionHealthState.NotVisible;
                    reference.HealthDetail = adminScope ? "Connection not found in the environment" : "Connection not visible to the signed-in account";
                }
            }
        }

        internal static string Str(JToken token)
        {
            return token != null && token.Type == JTokenType.String ? (string)token : null;
        }

        internal static DateTime? Date(JToken token)
        {
            if (token == null) return null;
            if (token.Type == JTokenType.Date) return ((DateTime)token).ToUniversalTime();

            DateTime value;
            return token.Type == JTokenType.String
                   && DateTime.TryParse((string)token, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value)
                ? value
                : (DateTime?)null;
        }
    }

    /// <summary>Reads recent run history of a cloud flow from the Power Automate API.</summary>
    public sealed class FlowRunClient
    {
        public const string Resource = "https://service.flow.microsoft.com/";
        private const string BaseUrl = "https://api.flow.microsoft.com";

        private readonly PowerPlatformHttpClient _http;

        public FlowRunClient(PowerPlatformHttpClient http)
        {
            if (http == null) throw new ArgumentNullException("http");
            _http = http;
        }

        public IReadOnlyList<FlowRunInfo> GetRecentRuns(string environmentId, Guid workflowId, int top, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(environmentId))
            {
                throw new ArgumentException("The environment id is unknown. Set it in Settings.", "environmentId");
            }

            var url = string.Format(
                "{0}/providers/Microsoft.ProcessSimple/environments/{1}/flows/{2}/runs?api-version=2016-11-01&$top={3}",
                BaseUrl,
                Uri.EscapeDataString(environmentId.Trim()),
                workflowId.ToString("D"),
                Math.Max(1, Math.Min(top, 50)));

            return ParseRuns(_http.GetJson(Resource, url, cancellationToken)).ToList();
        }

        internal static IEnumerable<FlowRunInfo> ParseRuns(JObject json)
        {
            var items = json["value"] as JArray;
            if (items == null)
            {
                yield break;
            }

            foreach (var item in items.OfType<JObject>())
            {
                var properties = item["properties"] as JObject ?? new JObject();
                yield return new FlowRunInfo
                {
                    RunId = ConnectionHealthClient.Str(item["name"]),
                    Status = ConnectionHealthClient.Str(properties["status"]),
                    StartTime = ConnectionHealthClient.Date(properties["startTime"]),
                    EndTime = ConnectionHealthClient.Date(properties["endTime"]),
                    TriggerName = ConnectionHealthClient.Str(properties.SelectToken("trigger.name")),
                    ErrorCode = ConnectionHealthClient.Str(properties.SelectToken("error.code")),
                    ErrorMessage = ConnectionHealthClient.Str(properties.SelectToken("error.message"))
                };
            }
        }
    }
}
