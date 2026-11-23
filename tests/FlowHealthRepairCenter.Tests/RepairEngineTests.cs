using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;
using Xunit;

namespace FlowHealthRepairCenter.Tests
{
    public class RepairEngineTests
    {
        private readonly FakeGateway _gateway = new FakeGateway();

        private sealed class Scenario
        {
            public AuditSnapshot Snapshot { get; set; }
            public ConnectionReferenceInfo Reference { get; set; }
            public RepairPlan Plan { get; set; }
            public RepairItem Item { get; set; }
        }

        /// <summary>One reference bound to "conn-old", used by two flows, rebound to a Connected "conn-new".</summary>
        private Scenario Rebind(ConnectionHealthState targetHealth = ConnectionHealthState.Connected, string targetConnector = "shared_office365")
        {
            var reference = Snapshots.Reference("contoso_o365", "conn-old", health: ConnectionHealthState.Error);
            var snapshot = Snapshots.Create(
                _gateway.OrganizationId,
                new[] { Snapshots.Flow("Approval", FlowState.On, "contoso_o365"), Snapshots.Flow("Notify", FlowState.On, "contoso_o365") },
                new[] { reference });

            _gateway.References[reference.Id] = new LiveConnectionReference
            {
                Id = reference.Id,
                LogicalName = reference.LogicalName,
                ConnectorId = reference.ConnectorId,
                ConnectionId = "conn-old",
                IsActive = true
            };

            var plan = RepairPlanner.CreatePlan(snapshot);
            var item = RepairPlanner.PlanRebind(snapshot, reference, new ConnectionCandidate
            {
                ConnectionName = "conn-new",
                ConnectorName = targetConnector,
                HealthState = targetHealth,
                Source = ConnectionCandidateSource.ManagementApi
            });
            RepairPlanner.AddOrReplace(plan, item);

            return new Scenario { Snapshot = snapshot, Reference = reference, Plan = plan, Item = item };
        }

        private RepairExecutionResult Execute(Scenario s, bool approve = true, CancellationToken token = default(CancellationToken))
        {
            var executor = new RepairExecutor(_gateway, (d, t) => { }, TimeSpan.Zero);
            var approved = approve ? new List<Guid> { s.Item.ItemId } : new List<Guid>();
            return executor.Execute(s.Plan, approved, new ExecutionIdentity { UserName = "tester", ToolVersion = "1.0" }, token);
        }

        // ---- Planner

        [Fact]
        public void Candidates_are_same_connector_without_current_and_connected_first()
        {
            var reference = Snapshots.Reference("contoso_o365", "conn-current");
            var other = Snapshots.Reference("contoso_o365_b", "conn-other", health: ConnectionHealthState.NotChecked);
            var otherConnector = Snapshots.Reference("contoso_sp", "conn-sp", connector: "shared_sharepointonline");
            var snapshot = Snapshots.Create(Guid.NewGuid(), new FlowInventoryItem[0], new[] { reference, other, otherConnector });

            var known = new[]
            {
                new ConnectionStatusInfo { ConnectionName = "conn-current", ApiName = "shared_office365", State = ConnectionHealthState.Connected },
                new ConnectionStatusInfo { ConnectionName = "conn-broken", ApiName = "shared_office365", State = ConnectionHealthState.Error },
                new ConnectionStatusInfo { ConnectionName = "conn-good", ApiName = "shared_office365", State = ConnectionHealthState.Connected },
                new ConnectionStatusInfo { ConnectionName = "conn-sp2", ApiName = "shared_sharepointonline", State = ConnectionHealthState.Connected }
            };

            var candidates = RepairPlanner.GetCandidates(snapshot, reference, known).Select(c => c.ConnectionName).ToList();

            Assert.Equal(new[] { "conn-good", "conn-other", "conn-broken" }, candidates);
        }

        [Fact]
        public void Rebind_lists_every_impacted_flow()
        {
            var s = Rebind();

            Assert.Equal(new[] { "Approval", "Notify" }, s.Item.ImpactedFlows);
            Assert.Equal("conn-old", s.Item.BeforeValue);
            Assert.Equal("conn-new", s.Item.AfterValue);
        }

        [Fact]
        public void AddOrReplace_keeps_one_item_per_target()
        {
            var s = Rebind();
            RepairPlanner.AddOrReplace(s.Plan, RepairPlanner.PlanRebind(s.Snapshot, s.Reference, new ConnectionCandidate { ConnectionName = "conn-third", ConnectorName = "shared_office365" }));

            var item = Assert.Single(s.Plan.Items);
            Assert.Equal("conn-third", item.AfterValue);
        }

        // ---- Preflight

        [Fact]
        public void Preflight_ready_when_everything_is_verified()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.Ready, s.Item.Status);
            Assert.Contains(s.Item.Checks, c => c.Name == RepairPreflight.CheckImpact && c.Outcome == CheckOutcome.Warning && c.Detail.Contains("FHRC011"));
            Assert.Equal(0, _gateway.Writes);
        }

        [Fact]
        public void Preflight_blocks_when_connection_changed_since_audit()
        {
            var s = Rebind();
            _gateway.References[s.Reference.Id].ConnectionId = "changed-by-someone";

            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.Blocked, s.Item.Status);
        }

        [Fact]
        public void Preflight_blocks_other_organization()
        {
            var s = Rebind();
            _gateway.OrganizationId = Guid.NewGuid();

            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.Blocked, s.Item.Status);
        }

        [Fact]
        public void Preflight_blocks_connector_mismatch()
        {
            var s = Rebind(targetConnector: "shared_sharepointonline");
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.Blocked, s.Item.Status);
        }

        [Fact]
        public void Preflight_blocks_broken_target()
        {
            var s = Rebind(targetHealth: ConnectionHealthState.Error);
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.Blocked, s.Item.Status);
        }

        [Fact]
        public void Preflight_blocks_without_write_access()
        {
            var s = Rebind();
            _gateway.NoWriteAccess.Add(s.Reference.Id);

            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.Blocked, s.Item.Status);
        }

        [Fact]
        public void Unverified_target_needs_manual_intervention_unless_allowed()
        {
            var s = Rebind(targetHealth: ConnectionHealthState.NotChecked);

            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);
            Assert.Equal(RepairItemStatus.ManualInterventionRequired, s.Item.Status);

            s.Plan.AllowUnverifiedTargets = true;
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);
            Assert.Equal(RepairItemStatus.Ready, s.Item.Status);
        }

        [Fact]
        public void Turn_on_is_blocked_by_critical_findings()
        {
            var flow = Snapshots.Flow("Broken", FlowState.Off);
            var finding = new AuditFinding { RuleId = "FHRC001", Severity = Severity.Critical, WorkflowId = flow.WorkflowId };
            var snapshot = Snapshots.Create(_gateway.OrganizationId, new[] { flow }, new ConnectionReferenceInfo[0], new[] { finding });
            _gateway.Flows[flow.WorkflowId] = new LiveFlow { Id = flow.WorkflowId, Name = flow.Name, State = FlowState.Off };

            var plan = RepairPlanner.CreatePlan(snapshot);
            var item = RepairPlanner.PlanFlowState(snapshot, flow, FlowState.On);
            plan.Items.Add(item);
            RepairPreflight.Run(plan, snapshot, _gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.Blocked, item.Status);
        }

        [Fact]
        public void Turn_off_is_ready_with_advisory_warning()
        {
            var flow = Snapshots.Flow("Running", FlowState.On);
            var snapshot = Snapshots.Create(_gateway.OrganizationId, new[] { flow }, new ConnectionReferenceInfo[0]);
            _gateway.Flows[flow.WorkflowId] = new LiveFlow { Id = flow.WorkflowId, Name = flow.Name, State = FlowState.On };

            var plan = RepairPlanner.CreatePlan(snapshot);
            var item = RepairPlanner.PlanFlowState(snapshot, flow, FlowState.Off);
            plan.Items.Add(item);
            RepairPreflight.Run(plan, snapshot, _gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.Ready, item.Status);
            Assert.Contains(item.Checks, c => c.Outcome == CheckOutcome.Warning && !c.Required);
        }

        // ---- Executor

        [Fact]
        public void Executes_once_and_verifies()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);

            var result = Execute(s);

            var item = Assert.Single(result.Items);
            Assert.Equal(RepairItemStatus.Succeeded, item.Status);
            Assert.Equal("conn-new", item.ObservedValue);
            Assert.Equal("conn-old", item.BeforeValue);
            Assert.Equal(1, _gateway.Writes);
            Assert.Equal("conn-new", _gateway.References[s.Reference.Id].ConnectionId);
        }

        [Fact]
        public void Nothing_runs_without_approval()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);

            var result = Execute(s, approve: false);

            Assert.Equal(RepairItemStatus.Skipped, Assert.Single(result.Items).Status);
            Assert.Equal(0, _gateway.Writes);
        }

        [Fact]
        public void Items_that_are_not_ready_never_run_even_if_approved()
        {
            var s = Rebind();

            var result = Execute(s); // preflight not run: status Planned

            Assert.Equal(RepairItemStatus.Skipped, Assert.Single(result.Items).Status);
            Assert.Equal(0, _gateway.Writes);
        }

        [Fact]
        public void State_changed_after_approval_is_skipped_without_writing()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);
            _gateway.References[s.Reference.Id].ConnectionId = "changed-after-approval";

            var result = Execute(s);

            Assert.Equal(RepairItemStatus.Skipped, Assert.Single(result.Items).Status);
            Assert.Equal(0, _gateway.Writes);
        }

        [Fact]
        public void Wrong_organization_at_execution_writes_nothing()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);
            _gateway.OrganizationId = Guid.NewGuid();

            var result = Execute(s);

            Assert.All(result.Items, i => Assert.Equal(RepairItemStatus.Skipped, i.Status));
            Assert.Equal(0, _gateway.Writes);
        }

        [Fact]
        public void Failed_write_with_unchanged_state_is_failed()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);
            _gateway.WriteError = new InvalidOperationException("Principal user is missing prvWriteConnectionReference");

            var result = Execute(s);

            var item = Assert.Single(result.Items);
            Assert.Equal(RepairItemStatus.Failed, item.Status);
            Assert.Contains("prvWriteConnectionReference", item.Message);
            Assert.Equal(1, _gateway.Writes);
        }

        [Fact]
        public void Write_error_but_change_applied_is_succeeded_with_note()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);
            _gateway.WriteError = new TimeoutException("timeout");
            _gateway.ApplyBeforeThrowing = true;

            var item = Assert.Single(Execute(s).Items);

            Assert.Equal(RepairItemStatus.Succeeded, item.Status);
            Assert.Contains("timeout", item.Message);
        }

        [Fact]
        public void Unconfirmed_change_is_uncertain_and_never_retried()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);
            _gateway.WritesNeverVisible = true;

            var item = Assert.Single(Execute(s).Items);

            Assert.Equal(RepairItemStatus.Uncertain, item.Status);
            Assert.Equal(1, _gateway.Writes);
        }

        [Fact]
        public void Cancellation_skips_remaining_items()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var item = Assert.Single(Execute(s, token: cts.Token).Items);
                Assert.Equal(RepairItemStatus.Skipped, item.Status);
            }

            Assert.Equal(0, _gateway.Writes);
        }

        [Fact]
        public void Rollback_plan_reverses_successful_items()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);
            var execution = Execute(s);

            var rollback = RepairPlanner.CreateRollbackPlan(execution);

            var item = Assert.Single(rollback.Items);
            Assert.Equal(RepairActionType.RebindConnectionReference, item.ActionType);
            Assert.Equal("conn-new", item.BeforeValue);
            Assert.Equal("conn-old", item.AfterValue);
            Assert.Equal(RepairItemStatus.Planned, item.Status);
            Assert.Equal(ConnectionCandidateSource.PreviousValue, item.TargetConnection.Source);
        }

        [Fact]
        public void Rollback_preflight_requires_manual_intervention_for_unverified_previous_connection()
        {
            var s = Rebind();
            RepairPreflight.Run(s.Plan, s.Snapshot, _gateway, CancellationToken.None);
            var rollback = RepairPlanner.CreateRollbackPlan(Execute(s));

            RepairPreflight.Run(rollback, s.Snapshot, _gateway, CancellationToken.None);

            Assert.Equal(RepairItemStatus.ManualInterventionRequired, Assert.Single(rollback.Items).Status);
        }
    }
}
