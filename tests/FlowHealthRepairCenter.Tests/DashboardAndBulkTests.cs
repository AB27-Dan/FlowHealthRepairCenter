using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Dashboard;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Parsing;
using FlowHealthRepairCenter.Core.Repair;
using Xunit;

namespace FlowHealthRepairCenter.Tests
{
    public class DashboardAndBulkTests
    {
        private static readonly Guid FlowA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        private static readonly Guid FlowB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        private static readonly Guid Outside = Guid.Parse("cccccccc-0000-0000-0000-000000000003");

        private static RunRecord Run(Guid flow, DateTime startUtc, string status, string error = null)
        {
            return new RunRecord { WorkflowId = flow, StartUtc = startUtc, Status = status, ErrorCode = error, ErrorMessage = error == null ? null : "Details of " + error, RunName = "run-" + startUtc.Ticks };
        }

        // ---- Run statistics

        [Theory]
        [InlineData("Succeeded", RunOutcome.Succeeded)]
        [InlineData("Success", RunOutcome.Succeeded)]
        [InlineData("Failed", RunOutcome.Failed)]
        [InlineData("TimedOut", RunOutcome.Failed)]
        [InlineData("Cancelled", RunOutcome.Cancelled)]
        [InlineData("Canceled", RunOutcome.Cancelled)]
        [InlineData("Running", RunOutcome.Running)]
        [InlineData("", RunOutcome.Other)]
        [InlineData(null, RunOutcome.Other)]
        public void Status_text_is_normalised(string status, RunOutcome expected)
        {
            Assert.Equal(expected, RunStatisticsBuilder.Normalize(status));
        }

        [Fact]
        public void Statistics_count_outcomes_rank_failing_flows_and_list_recent_failures()
        {
            var to = DateTime.UtcNow;
            var from = to.AddDays(-7);
            var runs = new[]
            {
                Run(FlowA, to.AddHours(-1), "Failed", "ActionFailed"),
                Run(FlowA, to.AddHours(-2), "Failed", "Unauthorized"),
                Run(FlowA, to.AddHours(-3), "Succeeded"),
                Run(FlowB, to.AddHours(-4), "Succeeded"),
                Run(FlowB, to.AddHours(-5), "Cancelled"),
                Run(FlowB, to.AddDays(-10), "Failed", "TooOld"),      // outside the period
                Run(Outside, to.AddHours(-1), "Failed", "OtherScope") // not in the selected scope
            };
            var names = new Dictionary<Guid, string> { { FlowA, "Approval" }, { FlowB, "Notify" } };

            var data = new DashboardData();
            RunStatisticsBuilder.Fill(data, runs, names, from, to, restrictToKnownFlows: true);

            Assert.Equal(5, data.TotalRuns);
            Assert.Equal(2, data.Succeeded);
            Assert.Equal(2, data.Failed);
            Assert.Equal(1, data.Cancelled);
            Assert.Equal(0.5, data.SuccessRate);
            Assert.Equal(1, data.FlowsWithFailures);

            var top = data.PerFlow.First();
            Assert.Equal("Approval", top.FlowName);
            Assert.Equal(2, top.Failed);
            Assert.Equal("ActionFailed", top.LastErrorCode);

            Assert.Equal(new[] { "ActionFailed", "Unauthorized" }, data.RecentFailures.Select(f => f.ErrorCode));
            Assert.DoesNotContain(data.RecentFailures, f => f.ErrorCode == "OtherScope" || f.ErrorCode == "TooOld");
        }

        [Fact]
        public void Every_day_in_the_period_has_a_bucket()
        {
            var to = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);
            var from = to.AddDays(-7);
            var data = new DashboardData();

            RunStatisticsBuilder.Fill(data, new[] { Run(FlowA, to.AddDays(-2), "Succeeded") }, new Dictionary<Guid, string> { { FlowA, "A" } }, from, to, true);

            Assert.False(data.HourlyBuckets);
            Assert.InRange(data.Days.Count, 8, 9); // local-time boundaries can add one day
            Assert.Equal(1, data.Days.Sum(d => d.Total));
        }

        [Fact]
        public void Short_periods_use_hourly_buckets()
        {
            var to = DateTime.UtcNow;
            var data = new DashboardData();

            RunStatisticsBuilder.Fill(data, new RunRecord[0], new Dictionary<Guid, string>(), to.AddDays(-1), to, true);

            Assert.True(data.HourlyBuckets);
            Assert.InRange(data.Days.Count, 24, 26);
            Assert.Null(data.SuccessRate);
        }

        [Fact]
        public void Long_error_messages_are_trimmed_to_one_line()
        {
            var message = "line1\r\nline2 " + new string('x', 2000);
            var trimmed = RunStatisticsBuilder.Trim(message);

            Assert.DoesNotContain("\n", trimmed);
            Assert.True(trimmed.Length <= RunStatisticsBuilder.MaxErrorMessageLength + 3);
        }

        // ---- Child flows

        [Fact]
        public void Child_flow_actions_are_found_in_nested_scopes()
        {
            var json = @"{ ""properties"": { ""connectionReferences"": {}, ""definition"": { ""actions"": {
                ""Scope"": { ""type"": ""Scope"", ""actions"": {
                    ""Run_child"": { ""type"": ""Workflow"", ""inputs"": { ""host"": { ""workflowReferenceName"": """ + FlowB + @""" } } },
                    ""Condition"": { ""type"": ""If"", ""else"": { ""actions"": {
                        ""Run_child_again"": { ""type"": ""Workflow"", ""inputs"": { ""host"": { ""workflowReferenceName"": """ + FlowB + @""" } } },
                        ""Run_other"": { ""type"": ""Workflow"", ""inputs"": { ""host"": { ""workflowReferenceName"": """ + Outside + @""" } } }
                    } } }
                } } } } } }";

            var result = FlowDefinitionParser.Parse(FlowA, json);

            Assert.True(result.Success);
            Assert.Equal(new[] { FlowB, Outside }, result.ChildFlowIds);
        }

        [Fact]
        public void Children_turn_on_first_and_parents_turn_off_first()
        {
            var parent = Snapshots.Flow("Parent", FlowState.Off);
            var child = Snapshots.Flow("Child", FlowState.Off);
            var grandChild = Snapshots.Flow("GrandChild", FlowState.Off);
            parent.ChildFlowIds.Add(child.WorkflowId);
            child.ChildFlowIds.Add(grandChild.WorkflowId);
            var snapshot = Snapshots.Create(Guid.NewGuid(), new[] { parent, child, grandChild }, new ConnectionReferenceInfo[0]);

            var plan = RepairPlanner.CreatePlan(snapshot);
            plan.Items.Add(RepairPlanner.PlanFlowState(snapshot, parent, FlowState.On));
            plan.Items.Add(RepairPlanner.PlanFlowState(snapshot, child, FlowState.On));
            plan.Items.Add(RepairPlanner.PlanFlowState(snapshot, grandChild, FlowState.On));
            RepairPlanner.OrderForExecution(plan, snapshot);
            Assert.Equal(new[] { "GrandChild", "Child", "Parent" }, plan.Items.Select(i => i.TargetName));

            foreach (var f in snapshot.Flows) f.State = FlowState.On;
            var off = RepairPlanner.CreatePlan(snapshot);
            off.Items.Add(RepairPlanner.PlanFlowState(snapshot, grandChild, FlowState.Off));
            off.Items.Add(RepairPlanner.PlanFlowState(snapshot, parent, FlowState.Off));
            off.Items.Add(RepairPlanner.PlanFlowState(snapshot, child, FlowState.Off));
            RepairPlanner.OrderForExecution(off, snapshot);
            Assert.Equal(new[] { "Parent", "Child", "GrandChild" }, off.Items.Select(i => i.TargetName));
        }

        [Fact]
        public void Preflight_warns_about_child_flows_that_stay_off()
        {
            var gateway = new FakeGateway();
            var parent = Snapshots.Flow("Parent", FlowState.Off);
            var child = Snapshots.Flow("Child", FlowState.Off);
            parent.ChildFlowIds.Add(child.WorkflowId);
            var snapshot = Snapshots.Create(gateway.OrganizationId, new[] { parent, child }, new ConnectionReferenceInfo[0]);
            gateway.Flows[parent.WorkflowId] = new LiveFlow { Id = parent.WorkflowId, Name = "Parent", State = FlowState.Off };
            gateway.Flows[child.WorkflowId] = new LiveFlow { Id = child.WorkflowId, Name = "Child", State = FlowState.Off };

            var plan = RepairPlanner.CreatePlan(snapshot);
            var item = RepairPlanner.PlanFlowState(snapshot, parent, FlowState.On);
            plan.Items.Add(item);
            RepairPreflight.Run(plan, snapshot, gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.Ready, item.Status); // advisory only
            Assert.Contains(item.Checks, c => c.Name == RepairPreflight.CheckChildFlows && c.Outcome == CheckOutcome.Warning && c.Detail.Contains("Child"));

            // Adding the child to the same plan clears the warning.
            plan.Items.Add(RepairPlanner.PlanFlowState(snapshot, child, FlowState.On));
            RepairPreflight.Run(plan, snapshot, gateway, CancellationToken.None);
            Assert.Contains(item.Checks, c => c.Name == RepairPreflight.CheckChildFlows && c.Outcome == CheckOutcome.Passed);
        }

        [Fact]
        public void Preflight_warns_when_turning_off_a_child_that_active_flows_call()
        {
            var gateway = new FakeGateway();
            var parent = Snapshots.Flow("Parent", FlowState.On);
            var child = Snapshots.Flow("Child", FlowState.On);
            parent.ChildFlowIds.Add(child.WorkflowId);
            var snapshot = Snapshots.Create(gateway.OrganizationId, new[] { parent, child }, new ConnectionReferenceInfo[0]);
            gateway.Flows[child.WorkflowId] = new LiveFlow { Id = child.WorkflowId, Name = "Child", State = FlowState.On };

            var plan = RepairPlanner.CreatePlan(snapshot);
            var item = RepairPlanner.PlanFlowState(snapshot, child, FlowState.Off);
            plan.Items.Add(item);
            RepairPreflight.Run(plan, snapshot, gateway, CancellationToken.None);

            Assert.Contains(item.Checks, c => c.Name == RepairPreflight.CheckCallers && c.Detail.Contains("Parent"));
        }

        [Fact]
        public void Bulk_execution_runs_items_in_dependency_order()
        {
            var gateway = new FakeGateway();
            var parent = Snapshots.Flow("Parent", FlowState.Off);
            var child = Snapshots.Flow("Child", FlowState.Off);
            parent.ChildFlowIds.Add(child.WorkflowId);
            var snapshot = Snapshots.Create(gateway.OrganizationId, new[] { parent, child }, new ConnectionReferenceInfo[0]);
            gateway.Flows[parent.WorkflowId] = new LiveFlow { Id = parent.WorkflowId, Name = "Parent", State = FlowState.Off };
            gateway.Flows[child.WorkflowId] = new LiveFlow { Id = child.WorkflowId, Name = "Child", State = FlowState.Off };

            var plan = RepairPlanner.CreatePlan(snapshot);
            plan.Items.Add(RepairPlanner.PlanFlowState(snapshot, parent, FlowState.On));
            plan.Items.Add(RepairPlanner.PlanFlowState(snapshot, child, FlowState.On));
            RepairPlanner.OrderForExecution(plan, snapshot);
            RepairPreflight.Run(plan, snapshot, gateway, CancellationToken.None);

            var result = new RepairExecutor(gateway, (d, t) => { }, TimeSpan.Zero)
                .Execute(plan, plan.Items.Select(i => i.ItemId).ToList(), new ExecutionIdentity(), CancellationToken.None);

            Assert.Equal(new[] { "Child", "Parent" }, result.Items.Select(i => i.TargetName));
            Assert.All(result.Items, i => Assert.Equal(RepairItemStatus.Succeeded, i.Status));
            Assert.Equal(FlowState.On, gateway.Flows[parent.WorkflowId].State);
        }
    }
}
