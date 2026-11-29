using System;
using System.IO;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Compare;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;
using FlowHealthRepairCenter.Reporting;
using Xunit;

namespace FlowHealthRepairCenter.Tests
{
    public class CompareAndReportTests
    {
        [Fact]
        public void Identical_snapshots_have_no_differences()
        {
            var flow = Snapshots.Flow("A", FlowState.On, "contoso_o365");
            var reference = Snapshots.Reference("contoso_o365", "c1");
            var baseline = Snapshots.Create(Guid.NewGuid(), new[] { flow }, new[] { reference });
            var current = Snapshots.Create(Guid.NewGuid(), new[] { flow }, new[] { Snapshots.Reference("contoso_o365", "different-connection-id") });

            Assert.Empty(SnapshotComparer.Compare(baseline, current));
        }

        [Fact]
        public void Differences_are_detected_and_ranked()
        {
            var flowA = Snapshots.Flow("A", FlowState.On, "contoso_o365");
            var flowB = Snapshots.Flow("B", FlowState.On);
            var baseline = Snapshots.Create(Guid.NewGuid(),
                new[] { flowA, flowB },
                new[] { Snapshots.Reference("contoso_o365", "c1"), Snapshots.Reference("contoso_dv", "c2", connector: "shared_commondataserviceforapps") });

            // Same workflow id for A (solution import keeps it), now off and missing its reference record.
            var flowAHere = Snapshots.Flow("A", FlowState.Off, "contoso_o365");
            flowAHere.WorkflowId = flowA.WorkflowId;
            var current = Snapshots.Create(Guid.NewGuid(),
                new[] { flowAHere, Snapshots.Flow("C", FlowState.On) },
                new[] { Snapshots.Reference("contoso_dv", null, connector: "shared_commondataserviceforapps") });

            var differences = SnapshotComparer.Compare(baseline, current);

            Assert.Equal(Severity.Critical, differences.First().Severity); // contoso_o365 missing but used
            Assert.Contains(differences, d => d.Key == "B" && d.Kind == DifferenceKind.OnlyInBaseline);
            Assert.Contains(differences, d => d.Key == "C" && d.Kind == DifferenceKind.OnlyInCurrent);
            Assert.Contains(differences, d => d.Key == "A" && d.Property == "State");
            Assert.Contains(differences, d => d.Key == "contoso_dv" && d.Property == "Connection bound");
        }

        [Fact]
        public void Snapshot_round_trips_through_json()
        {
            var flow = Snapshots.Flow("A", FlowState.Suspended, "contoso_o365");
            flow.Solutions.Add("ContosoCore");
            var finding = new AuditFinding { RuleId = "FHRC001", Severity = Severity.Critical, WorkflowId = flow.WorkflowId, FlowName = "A" };
            finding.Evidence["referenceRecordFound"] = "false";
            var original = Snapshots.Create(Guid.NewGuid(), new[] { flow }, new[] { Snapshots.Reference("contoso_o365", "c1", health: ConnectionHealthState.Connected) }, new[] { finding }, "ContosoCore");
            original.EnvironmentId = "env-1";

            var path = Path.GetTempFileName();
            try
            {
                ReportExporter.WriteSnapshotJson(original, path);
                var copy = ReportExporter.ReadSnapshotJson(path);

                Assert.Equal(original.SnapshotId, copy.SnapshotId);
                Assert.Equal(original.OrganizationId, copy.OrganizationId);
                Assert.Equal("env-1", copy.EnvironmentId);
                Assert.Equal("ContosoCore", copy.SolutionUniqueName);
                var copiedFlow = Assert.Single(copy.Flows);
                Assert.Equal(FlowState.Suspended, copiedFlow.State);
                Assert.Equal("ContosoCore", Assert.Single(copiedFlow.Solutions));
                Assert.Equal("contoso_o365", Assert.Single(copiedFlow.References).ConnectionReferenceLogicalName);
                Assert.Equal(ConnectionHealthState.Connected, Assert.Single(copy.ConnectionReferences).HealthState);
                Assert.Equal("false", Assert.Single(copy.Findings).Evidence["referenceRecordFound"]);
                Assert.Equal(finding.FindingId, copy.Findings[0].FindingId);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Reading_a_non_snapshot_file_fails_clearly()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "{ \"hello\": 1 }");
                Assert.Throws<InvalidDataException>(() => ReportExporter.ReadSnapshotJson(path));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Execution_report_contains_audit_trail()
        {
            var gateway = new FakeGateway();
            var reference = Snapshots.Reference("contoso_o365", "conn-old", health: ConnectionHealthState.Error);
            var snapshot = Snapshots.Create(gateway.OrganizationId, new[] { Snapshots.Flow("A", FlowState.On, "contoso_o365") }, new[] { reference });
            gateway.References[reference.Id] = new LiveConnectionReference { Id = reference.Id, LogicalName = reference.LogicalName, ConnectorId = reference.ConnectorId, ConnectionId = "conn-old", IsActive = true };

            var plan = RepairPlanner.CreatePlan(snapshot);
            var item = RepairPlanner.PlanRebind(snapshot, reference, new ConnectionCandidate { ConnectionName = "conn-new", ConnectorName = "shared_office365", HealthState = ConnectionHealthState.Connected });
            plan.Items.Add(item);
            RepairPreflight.Run(plan, snapshot, gateway, CancellationToken.None);
            var execution = new RepairExecutor(gateway, (d, t) => { }, TimeSpan.Zero)
                .Execute(plan, new[] { item.ItemId }, new ExecutionIdentity { UserName = "tester@contoso.com", ToolVersion = "1.0.0.0" }, CancellationToken.None);

            var csv = Path.GetTempFileName();
            var json = Path.GetTempFileName();
            try
            {
                ReportExporter.WriteExecutionCsv(execution, csv);
                ReportExporter.WriteExecutionJson(execution, json);
                var csvText = File.ReadAllText(csv);
                var jsonText = File.ReadAllText(json);

                Assert.Contains(execution.ExecutionId.ToString("D"), csvText);
                Assert.Contains("tester@contoso.com", csvText);
                Assert.Contains("Succeeded", csvText);
                Assert.Contains("conn-old", csvText);
                Assert.Contains("\"Status\": \"Succeeded\"", jsonText);
            }
            finally
            {
                File.Delete(csv);
                File.Delete(json);
            }
        }
    }
}
