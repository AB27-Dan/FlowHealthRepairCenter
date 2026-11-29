using System;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using FlowHealthRepairCenter.Core.Audit;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Management;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FlowHealthRepairCenter.Tests
{
    public class ManagementTests
    {
        // ---- Connections API parsing

        [Fact]
        public void Connected_connection_is_parsed()
        {
            var json = JObject.Parse(@"{ ""value"": [ {
                ""name"": ""shared-office365-1234"",
                ""properties"": {
                    ""apiId"": ""/providers/Microsoft.PowerApps/apis/shared_office365"",
                    ""displayName"": ""svc@contoso.com"",
                    ""statuses"": [ { ""status"": ""Connected"" } ],
                    ""createdBy"": { ""userPrincipalName"": ""admin@contoso.com"" },
                    ""createdTime"": ""2026-01-02T03:04:05Z""
                } } ] }");

            var connection = ConnectionHealthClient.ParseConnections(json).Single();

            Assert.Equal("shared-office365-1234", connection.ConnectionName);
            Assert.Equal("shared_office365", connection.ApiName);
            Assert.Equal(ConnectionHealthState.Connected, connection.State);
            Assert.Equal("admin@contoso.com", connection.CreatedBy);
            Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), connection.CreatedTime);
        }

        [Fact]
        public void Error_status_keeps_code_and_message()
        {
            var json = JObject.Parse(@"{ ""value"": [ { ""name"": ""c1"", ""properties"": {
                ""apiId"": ""/providers/Microsoft.PowerApps/apis/shared_sharepointonline"",
                ""statuses"": [ { ""status"": ""Error"", ""target"": ""token"", ""error"": { ""code"": ""Unauthenticated"", ""message"": ""Refresh token expired"" } } ] } } ] }");

            var connection = ConnectionHealthClient.ParseConnections(json).Single();

            Assert.Equal(ConnectionHealthState.Error, connection.State);
            Assert.Equal("Unauthenticated", connection.ErrorCode);
            Assert.Equal("Refresh token expired", connection.ErrorMessage);
        }

        [Fact]
        public void Missing_status_is_not_checked_rather_than_healthy()
        {
            var json = JObject.Parse(@"{ ""value"": [ { ""name"": ""c1"", ""properties"": { ""apiId"": ""/providers/Microsoft.PowerApps/apis/shared_x"" } } ] }");

            Assert.Equal(ConnectionHealthState.NotChecked, ConnectionHealthClient.ParseConnections(json).Single().State);
        }

        [Fact]
        public void ApplyHealth_distinguishes_admin_and_user_scope()
        {
            var bound = Snapshots.Reference("contoso_a", "missing-connection");
            var unbound = Snapshots.Reference("contoso_b", null);

            ConnectionHealthClient.ApplyHealth(new[] { bound, unbound }, new ConnectionStatusInfo[0], adminScope: true);
            Assert.Equal(ConnectionHealthState.NotFound, bound.HealthState);
            Assert.Equal(ConnectionHealthState.NotChecked, unbound.HealthState);

            ConnectionHealthClient.ApplyHealth(new[] { bound }, new ConnectionStatusInfo[0], adminScope: false);
            Assert.Equal(ConnectionHealthState.NotVisible, bound.HealthState);
        }

        [Fact]
        public void Urls_escape_the_environment()
        {
            Assert.Equal(
                "https://api.powerapps.com/providers/Microsoft.PowerApps/scopes/admin/environments/Default-abc/connections?api-version=2016-11-01",
                ConnectionHealthClient.BuildUrl("Default-abc", adminScope: true));
            Assert.Contains("%24", Uri.EscapeDataString("$")); // sanity
            Assert.Contains("environment%20eq%20%27Default-abc%27", ConnectionHealthClient.BuildUrl("Default-abc", adminScope: false));
        }

        [Fact]
        public void Runs_are_parsed()
        {
            var json = JObject.Parse(@"{ ""value"": [ { ""name"": ""0858"", ""properties"": {
                ""status"": ""Failed"", ""startTime"": ""2026-01-01T10:00:00Z"", ""endTime"": ""2026-01-01T10:00:05Z"",
                ""trigger"": { ""name"": ""When_a_row_is_added"" },
                ""error"": { ""code"": ""ActionFailed"", ""message"": ""An action failed."" } } } ] }");

            var run = FlowRunClient.ParseRuns(json).Single();

            Assert.Equal("Failed", run.Status);
            Assert.Equal("When_a_row_is_added", run.TriggerName);
            Assert.Equal("ActionFailed", run.ErrorCode);
            Assert.Equal(5, (run.EndTime.Value - run.StartTime.Value).TotalSeconds);
        }

        // ---- Health rules

        [Fact]
        public void Unusable_connection_is_critical_for_every_flow_using_it()
        {
            var reference = Snapshots.Reference("contoso_o365", "c1", health: ConnectionHealthState.Error);
            var flows = new[] { Snapshots.Flow("A", FlowState.On, "contoso_o365"), Snapshots.Flow("B", FlowState.On, "contoso_o365") };

            var findings = AuditEngine.CreateDefault().Run(new AuditContext(flows, new[] { reference }, true, connectionHealthChecked: true));

            Assert.Equal(2, findings.Count(f => f.RuleId == "FHRC004" && f.Severity == Severity.Critical));
        }

        [Fact]
        public void Health_rules_are_silent_when_health_was_not_checked()
        {
            var reference = Snapshots.Reference("contoso_o365", "c1", health: ConnectionHealthState.Error);
            var flows = new[] { Snapshots.Flow("A", FlowState.On, "contoso_o365") };

            var findings = AuditEngine.CreateDefault().Run(new AuditContext(flows, new[] { reference }, true, connectionHealthChecked: false));

            Assert.DoesNotContain(findings, f => f.RuleId == "FHRC004" || f.RuleId == "FHRC010");
        }

        [Fact]
        public void Not_visible_connection_is_reported_once_as_unknown()
        {
            var reference = Snapshots.Reference("contoso_o365", "c1", health: ConnectionHealthState.NotVisible);
            var flows = new[] { Snapshots.Flow("A", FlowState.On, "contoso_o365"), Snapshots.Flow("B", FlowState.On, "contoso_o365") };

            var findings = AuditEngine.CreateDefault().Run(new AuditContext(flows, new[] { reference }, true, connectionHealthChecked: true));

            var finding = Assert.Single(findings, f => f.RuleId == "FHRC010");
            Assert.Equal(Severity.Unknown, finding.Severity);
        }

        // ---- HTTP client

        [Fact]
        public void Throttled_requests_are_retried_honouring_retry_after()
        {
            var handler = new FakeHttpHandler()
                .Respond((HttpStatusCode)429, "{}", r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7)))
                .Respond(HttpStatusCode.OK, @"{ ""value"": [] }");
            var delays = new System.Collections.Generic.List<TimeSpan>();

            using (var client = new PowerPlatformHttpClient(new StaticTokenProvider(), handler, (d, t) => { delays.Add(d); return System.Threading.Tasks.Task.FromResult(0); }))
            {
                var json = client.GetJson("https://service.powerapps.com/", "https://api.powerapps.com/x", CancellationToken.None);
                Assert.NotNull(json["value"]);
            }

            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal(TimeSpan.FromSeconds(7), Assert.Single(delays));
        }

        [Fact]
        public void Gives_up_after_max_attempts()
        {
            var handler = new FakeHttpHandler();
            for (var i = 0; i < PowerPlatformHttpClient.MaxAttempts; i++)
            {
                handler.Respond(HttpStatusCode.ServiceUnavailable, "{}");
            }

            using (var client = new PowerPlatformHttpClient(new StaticTokenProvider(), handler, (d, t) => System.Threading.Tasks.Task.FromResult(0)))
            {
                var ex = Assert.Throws<ManagementApiException>(() => client.GetJson("r", "https://api.powerapps.com/x", CancellationToken.None));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
            }

            Assert.Equal(PowerPlatformHttpClient.MaxAttempts, handler.Requests.Count);
        }

        [Fact]
        public void Forbidden_is_not_retried_and_never_leaks_the_token()
        {
            var handler = new FakeHttpHandler()
                .Respond(HttpStatusCode.Forbidden, @"{ ""error"": { ""code"": ""AuthorizationFailed"", ""message"": ""No access"" } }");

            using (var client = new PowerPlatformHttpClient(new StaticTokenProvider(), handler, (d, t) => System.Threading.Tasks.Task.FromResult(0)))
            {
                var ex = Assert.Throws<ManagementApiException>(() => client.GetJson("r", "https://api.powerapps.com/x", CancellationToken.None));
                Assert.Equal("AuthorizationFailed", ex.ErrorCode);
                Assert.DoesNotContain(StaticTokenProvider.Token, ex.Message);
            }

            Assert.Single(handler.Requests);
        }

        // ---- Device code sign-in

        [Fact]
        public void Device_code_flow_polls_until_authorized_and_caches_the_token()
        {
            var handler = new FakeHttpHandler()
                .Respond(HttpStatusCode.OK, @"{ ""device_code"": ""dc"", ""user_code"": ""ABCD-EFGH"", ""verification_uri"": ""https://microsoft.com/devicelogin"", ""expires_in"": 900, ""interval"": 1 }")
                .Respond(HttpStatusCode.BadRequest, @"{ ""error"": ""authorization_pending"" }")
                .Respond(HttpStatusCode.OK, @"{ ""access_token"": """ + FakeJwt("user@contoso.com") + @""", ""refresh_token"": ""rt"", ""expires_in"": 3600 }");

            DeviceCodeInfo shown = null;
            using (var auth = new DeviceCodeAuthenticator("client", "organizations", handler, (d, t) => System.Threading.Tasks.Task.FromResult(0)))
            {
                auth.SignIn(ConnectionHealthClient.Resource, info => shown = info, CancellationToken.None);

                Assert.True(auth.IsSignedIn);
                Assert.Equal("user@contoso.com", auth.Account);
                Assert.Equal("ABCD-EFGH", shown.UserCode);

                // Cached: no extra HTTP request.
                auth.GetAccessToken(ConnectionHealthClient.Resource, CancellationToken.None);
                Assert.Equal(3, handler.Requests.Count);
                Assert.Contains("scope=https%3A%2F%2Fservice.powerapps.com%2F%2F.default+offline_access", handler.Bodies[0]);
            }
        }

        [Fact]
        public void Other_resources_use_the_refresh_token()
        {
            var handler = new FakeHttpHandler()
                .Respond(HttpStatusCode.OK, @"{ ""device_code"": ""dc"", ""user_code"": ""X"", ""expires_in"": 900, ""interval"": 1 }")
                .Respond(HttpStatusCode.OK, @"{ ""access_token"": ""a.b.c"", ""refresh_token"": ""rt1"", ""expires_in"": 3600 }")
                .Respond(HttpStatusCode.OK, @"{ ""access_token"": ""d.e.f"", ""refresh_token"": ""rt2"", ""expires_in"": 3600 }");

            using (var auth = new DeviceCodeAuthenticator("client", null, handler, (d, t) => System.Threading.Tasks.Task.FromResult(0)))
            {
                auth.SignIn(ConnectionHealthClient.Resource, null, CancellationToken.None);
                var token = auth.GetAccessToken(FlowRunClient.Resource, CancellationToken.None);

                Assert.Equal("d.e.f", token);
                Assert.Contains("grant_type=refresh_token", handler.Bodies[2]);
                Assert.Contains("refresh_token=rt1", handler.Bodies[2]);
            }
        }

        [Fact]
        public void Declined_sign_in_throws_and_leaves_signed_out()
        {
            var handler = new FakeHttpHandler()
                .Respond(HttpStatusCode.OK, @"{ ""device_code"": ""dc"", ""user_code"": ""X"", ""expires_in"": 900, ""interval"": 1 }")
                .Respond(HttpStatusCode.BadRequest, @"{ ""error"": ""authorization_declined"" }");

            using (var auth = new DeviceCodeAuthenticator("client", null, handler, (d, t) => System.Threading.Tasks.Task.FromResult(0)))
            {
                Assert.Throws<InvalidOperationException>(() => auth.SignIn(ConnectionHealthClient.Resource, null, CancellationToken.None));
                Assert.False(auth.IsSignedIn);
                Assert.Throws<NotSignedInException>(() => auth.GetAccessToken(ConnectionHealthClient.Resource, CancellationToken.None));
            }
        }

        [Fact]
        public void Scope_uses_v1_resource_form()
        {
            Assert.Equal("https://service.powerapps.com//.default", DeviceCodeAuthenticator.ScopeFor("https://service.powerapps.com/"));
            Assert.Equal("https://service.flow.microsoft.com//.default", DeviceCodeAuthenticator.ScopeFor("https://service.flow.microsoft.com"));
        }

        private static string FakeJwt(string upn)
        {
            Func<string, string> b64 = s => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return b64(@"{""alg"":""none""}") + "." + b64(@"{""upn"":""" + upn + @"""}") + ".sig";
        }
    }
}
