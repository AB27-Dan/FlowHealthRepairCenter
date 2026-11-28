using System;
using System.Linq;
using FlowHealthRepairCenter.Core.Dashboard;
using FlowHealthRepairCenter.Core.Models;
using Xunit;

namespace FlowHealthRepairCenter.Tests
{
    public class AttentionTests
    {
        // ---- Error catalog

        [Fact]
        public void Generic_action_failed_json_is_unwrapped_and_explained()
        {
            var raw = "{ \"code\": \"ActionFailed\", \"message\": \"An action failed. No dependent actions succeeded.\" }";

            var explained = ErrorCatalog.Explain("ActionFailed", raw);

            Assert.Equal("A step failed", explained.Title);
            Assert.Equal("An action failed. No dependent actions succeeded.", explained.Detail);
            Assert.Contains("red step", explained.WhatToDo);
        }

        [Fact]
        public void Nested_error_uses_the_inner_code()
        {
            var raw = "{\"error\":{\"code\":\"ActionFailed\",\"message\":\"{\\\"code\\\":\\\"Unauthorized\\\",\\\"message\\\":\\\"The token is expired.\\\"}\"}}";

            var explained = ErrorCatalog.Explain("ActionFailed", raw);

            Assert.Equal("Sign-in expired", explained.Title);
            Assert.True(explained.IsConnectionProblem);
            Assert.Equal("The token is expired.", explained.Detail);
        }

        [Theory]
        [InlineData("InvalidConnection", null, "Connection problem")]
        [InlineData(null, "Status code 403: the user does not have permission", "No permission")]
        [InlineData(null, "Rate limit is exceeded (429). Try again later.", "Throttled (too many requests)")]
        [InlineData("WorkflowRunActionRepetitionQuotaExceeded", null, "Loop limit reached")]
        [InlineData("ActionTimedOut", null, "Timed out")]
        [InlineData(null, "Resource not found (404)", "Item not found")]
        [InlineData("ExpressionEvaluationFailed", null, "Expression error")]
        [InlineData("DirectApiAuthorizationRequired", null, "Licence problem")]
        [InlineData(null, "Something completely unexpected", "Run failed")]
        public void Common_errors_get_plain_titles(string code, string message, string title)
        {
            Assert.Equal(title, ErrorCatalog.Explain(code, message).Title);
        }

        [Fact]
        public void Plain_text_messages_are_kept_on_one_line()
        {
            string code;
            var unwrapped = ErrorCatalog.Unwrap("Line one\r\n   line two", out code);

            Assert.Equal("Line one line two", unwrapped);
            Assert.Null(code);
        }

        // ---- Attention rules

        private static DashboardData Data(params DashboardFlow[] flows)
        {
            var data = new DashboardData { RunsAvailable = true };
            data.Flows.AddRange(flows);
            return data;
        }

        private static DashboardFlow Flow(string name, FlowState state, int? statusCode = null)
        {
            return new DashboardFlow
            {
                WorkflowId = Guid.NewGuid(),
                Name = name,
                State = state,
                StatusCode = statusCode ?? (state == FlowState.On ? 2 : state == FlowState.Off ? 1 : 3),
                OwnerIsDisabled = false
            };
        }

        private static FlowRunSummary Runs(DashboardFlow flow, int runs, int failed, RunOutcome last, string error = "ActionFailed")
        {
            return new FlowRunSummary
            {
                WorkflowId = flow.WorkflowId,
                FlowName = flow.Name,
                Runs = runs,
                Failed = failed,
                Succeeded = runs - failed,
                LastOutcome = last,
                LastErrorCode = failed > 0 ? error : null,
                LastFailureUtc = failed > 0 ? DateTime.UtcNow.AddHours(-1) : (DateTime?)null
            };
        }

        [Fact]
        public void Healthy_flows_are_not_listed()
        {
            var ok = Flow("Healthy", FlowState.On);
            var off = Flow("Off on purpose", FlowState.Off);
            var data = Data(ok, off);
            data.PerFlow.Add(Runs(ok, 10, 0, RunOutcome.Succeeded));

            Assert.Empty(AttentionBuilder.Build(data, null));
        }

        [Fact]
        public void Dlp_suspension_is_critical_and_named()
        {
            var flow = Flow("Blocked", FlowState.Suspended, 3);
            flow.SuspensionReason = "Connector 'HTTP' is blocked by policy 'Default'";

            var item = Assert.Single(AttentionBuilder.Build(Data(flow), null));

            Assert.Equal(AttentionLevel.Critical, item.Level);
            Assert.Contains("data policy", item.Problem);
            Assert.Contains("HTTP", item.Evidence);
        }

        [Fact]
        public void Other_suspension_is_reported_as_suspended_by_power_automate()
        {
            var item = Assert.Single(AttentionBuilder.Build(Data(Flow("Stopped", FlowState.Suspended, 99)), null));

            Assert.Equal("Suspended by Power Automate", item.Problem);
        }

        [Fact]
        public void Failing_flow_is_critical_when_most_runs_fail()
        {
            var flow = Flow("Create Deal Terms", FlowState.On);
            var data = Data(flow);
            data.PerFlow.Add(Runs(flow, 50, 43, RunOutcome.Failed));

            var item = Assert.Single(AttentionBuilder.Build(data, null));

            Assert.Equal(AttentionLevel.Critical, item.Level);
            Assert.StartsWith("Failing", item.Problem);
            Assert.Contains("14 days", item.Explanation);
            Assert.Equal(43, item.FailedRuns);
        }

        [Fact]
        public void Occasional_failure_with_successful_last_run_is_a_warning()
        {
            var flow = Flow("Mostly fine", FlowState.On);
            var data = Data(flow);
            data.PerFlow.Add(Runs(flow, 100, 3, RunOutcome.Succeeded));

            Assert.Equal(AttentionLevel.Warning, Assert.Single(AttentionBuilder.Build(data, null)).Level);
        }

        [Fact]
        public void Off_flow_with_recent_failures_is_flagged_as_turned_off_after_failures()
        {
            var flow = Flow("Auto off", FlowState.Off);
            var data = Data(flow);
            data.PerFlow.Add(Runs(flow, 20, 20, RunOutcome.Failed, "InvalidConnection"));

            var item = Assert.Single(AttentionBuilder.Build(data, null));

            Assert.Equal("Turned off after failures", item.Problem);
            Assert.Equal(AttentionLevel.High, item.Level);
            Assert.Contains("connection", item.WhatToDo, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Audit_connection_problems_are_included_and_one_row_per_flow()
        {
            var flow = Flow("Uses broken reference", FlowState.On);
            var data = Data(flow);
            data.PerFlow.Add(Runs(flow, 10, 2, RunOutcome.Succeeded));

            var audit = Snapshots.Create(Guid.NewGuid(), new FlowInventoryItem[0], new ConnectionReferenceInfo[0], new[]
            {
                new AuditFinding { RuleId = "FHRC001", Severity = Severity.Critical, WorkflowId = flow.WorkflowId, Title = "Missing connection reference", Description = "No such reference.", RecommendedAction = "Import it.", ConnectionReferenceLogicalName = "contoso_x" },
                new AuditFinding { RuleId = "FHRC005", Severity = Severity.Info, WorkflowId = flow.WorkflowId, Title = "Flow is turned off" }
            });

            var item = Assert.Single(AttentionBuilder.Build(data, audit));

            Assert.Equal(AttentionLevel.Critical, item.Level);
            Assert.StartsWith("Connection problem", item.Problem);
            Assert.Contains("Failed recently (last run OK)", item.OtherProblems);
        }

        [Fact]
        public void Off_flow_with_connection_problem_is_high_not_critical()
        {
            var flow = Flow("Off and broken", FlowState.Off);
            var audit = Snapshots.Create(Guid.NewGuid(), new FlowInventoryItem[0], new ConnectionReferenceInfo[0], new[]
            {
                new AuditFinding { RuleId = "FHRC002", Severity = Severity.High, WorkflowId = flow.WorkflowId, Title = "Connection reference has no connection", Description = "Unbound.", RecommendedAction = "Bind it." }
            });

            var item = Assert.Single(AttentionBuilder.Build(Data(flow), audit));

            Assert.Equal(AttentionLevel.High, item.Level);
            Assert.Contains("will fail when it is turned on", item.Explanation);
        }

        [Fact]
        public void Disabled_owner_of_active_flow_is_a_warning()
        {
            var flow = Flow("Owner left", FlowState.On);
            flow.OwnerIsDisabled = true;
            flow.OwnerName = "Former Employee";

            var item = Assert.Single(AttentionBuilder.Build(Data(flow), null));

            Assert.Equal(AttentionLevel.Warning, item.Level);
            Assert.Contains("Former Employee", item.Explanation);
        }

        [Fact]
        public void Items_are_sorted_most_urgent_first()
        {
            var warning = Flow("Owner left", FlowState.On);
            warning.OwnerIsDisabled = true;
            var critical = Flow("Blocked", FlowState.Suspended, 3);

            var items = AttentionBuilder.Build(Data(warning, critical), null);

            Assert.Equal(new[] { "Blocked", "Owner left" }, items.Select(i => i.FlowName));
        }
    }
}
