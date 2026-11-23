using System;
using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Audit;
using FlowHealthRepairCenter.Core.Models;
using Xunit;

namespace FlowHealthRepairCenter.Tests
{
    public class AuditEngineTests
    {
        private static FlowInventoryItem Flow(string name, FlowState state = FlowState.On, params FlowReferenceUsage[] usages)
        {
            var flow = new FlowInventoryItem
            {
                WorkflowId = Guid.NewGuid(),
                Name = name,
                State = state,
                OwnerName = "Service Account",
                OwnerType = "systemuser",
                OwnerIsDisabled = false,
                DefinitionLoaded = true
            };
            foreach (var usage in usages)
            {
                usage.WorkflowId = flow.WorkflowId;
                flow.References.Add(usage);
            }
            return flow;
        }

        private static FlowReferenceUsage Uses(string referenceName, string apiName = "shared_office365")
        {
            return new FlowReferenceUsage
            {
                DefinitionKey = apiName,
                ApiName = apiName,
                Kind = ReferenceUsageKind.ConnectionReference,
                ConnectionReferenceLogicalName = referenceName
            };
        }

        private static ConnectionReferenceInfo Reference(string name, string connector = "shared_office365", string connectionId = "conn-1", bool active = true)
        {
            return new ConnectionReferenceInfo
            {
                Id = Guid.NewGuid(),
                LogicalName = name,
                ConnectorId = "/providers/Microsoft.PowerApps/apis/" + connector,
                ConnectionId = connectionId,
                IsActive = active
            };
        }

        private static IReadOnlyList<AuditFinding> Run(IEnumerable<FlowInventoryItem> flows, IEnumerable<ConnectionReferenceInfo> references, bool fullScope = true)
        {
            return AuditEngine.CreateDefault().Run(new AuditContext(flows.ToList(), references.ToList(), fullScope));
        }

        [Fact]
        public void Healthy_flow_has_no_findings()
        {
            var findings = Run(new[] { Flow("Healthy", FlowState.On, Uses("contoso_o365")) }, new[] { Reference("contoso_o365") });

            Assert.Empty(findings);
        }

        [Fact]
        public void Missing_reference_is_critical_and_confirmed()
        {
            var findings = Run(new[] { Flow("Approval", FlowState.On, Uses("contoso_missing")) }, new ConnectionReferenceInfo[0]);

            var finding = Assert.Single(findings, f => f.RuleId == "FHRC001");
            Assert.Equal(Severity.Critical, finding.Severity);
            Assert.Equal(FindingStatus.Confirmed, finding.Status);
            Assert.Equal("false", finding.Evidence["referenceRecordFound"]);
            Assert.False(finding.AutoRepairEligible);
        }

        [Fact]
        public void Reference_lookup_is_case_insensitive()
        {
            var findings = Run(new[] { Flow("Case", FlowState.On, Uses("Contoso_O365")) }, new[] { Reference("contoso_o365") });

            Assert.DoesNotContain(findings, f => f.RuleId == "FHRC001");
        }

        [Fact]
        public void Unbound_reference_is_high()
        {
            var findings = Run(new[] { Flow("Notify", FlowState.On, Uses("contoso_o365")) }, new[] { Reference("contoso_o365", connectionId: "") });

            Assert.Equal(Severity.High, Assert.Single(findings, f => f.RuleId == "FHRC002").Severity);
        }

        [Fact]
        public void Connector_mismatch_is_detected()
        {
            var findings = Run(
                new[] { Flow("Sync", FlowState.On, Uses("contoso_dv", "shared_commondataserviceforapps")) },
                new[] { Reference("contoso_dv", connector: "shared_office365") });

            Assert.Single(findings, f => f.RuleId == "FHRC003");
        }

        [Fact]
        public void Off_flow_is_info_and_suspended_flow_is_warning()
        {
            var findings = Run(new[] { Flow("Off", FlowState.Off), Flow("Suspended", FlowState.Suspended) }, new ConnectionReferenceInfo[0]);

            Assert.Equal(Severity.Info, findings.Single(f => f.FlowName == "Off").Severity);
            Assert.Equal(Severity.Warning, findings.Single(f => f.FlowName == "Suspended").Severity);
        }

        [Fact]
        public void Disabled_owner_is_warning()
        {
            var flow = Flow("Owned");
            flow.OwnerIsDisabled = true;

            Assert.Single(Run(new[] { flow }, new ConnectionReferenceInfo[0]), f => f.RuleId == "FHRC006");
        }

        [Fact]
        public void Unused_reference_is_reported_only_for_full_environment_scope()
        {
            var flows = new[] { Flow("A", FlowState.On, Uses("contoso_used")) };
            var references = new[] { Reference("contoso_used"), Reference("contoso_unused") };

            Assert.Single(Run(flows, references, fullScope: true), f => f.RuleId == "FHRC008");
            Assert.DoesNotContain(Run(flows, references, fullScope: false), f => f.RuleId == "FHRC008");
        }

        [Fact]
        public void Unused_reference_is_unverified_when_a_definition_failed()
        {
            var broken = Flow("Broken");
            broken.DefinitionError = "bad json";

            var finding = Run(new[] { broken }, new[] { Reference("contoso_unused") }).Single(f => f.RuleId == "FHRC008");

            Assert.Equal(FindingStatus.Unverified, finding.Status);
        }

        [Fact]
        public void Parse_failure_is_not_checked_rather_than_healthy()
        {
            var flow = Flow("Broken");
            flow.DefinitionError = "bad json";

            var finding = Assert.Single(Run(new[] { flow }, new ConnectionReferenceInfo[0]), f => f.RuleId == "FHRC009");
            Assert.Equal(FindingStatus.NotChecked, finding.Status);
        }

        [Fact]
        public void Each_embedded_connection_gets_its_own_finding()
        {
            var flow = Flow("Embedded", FlowState.On,
                new FlowReferenceUsage { DefinitionKey = "shared_office365", ApiName = "shared_office365", Kind = ReferenceUsageKind.EmbeddedConnection, EmbeddedConnectionName = "a" },
                new FlowReferenceUsage { DefinitionKey = "shared_sharepointonline", ApiName = "shared_sharepointonline", Kind = ReferenceUsageKind.EmbeddedConnection, EmbeddedConnectionName = "b" });

            Assert.Equal(2, Run(new[] { flow }, new ConnectionReferenceInfo[0]).Count(f => f.RuleId == "FHRC013"));
        }

        [Fact]
        public void Same_missing_reference_twice_in_one_flow_is_one_finding()
        {
            var flow = Flow("Twice", FlowState.On, Uses("contoso_missing"), Uses("contoso_missing"));

            Assert.Single(Run(new[] { flow }, new ConnectionReferenceInfo[0]), f => f.RuleId == "FHRC001");
        }

        [Fact]
        public void Inactive_reference_is_high()
        {
            var findings = Run(new[] { Flow("A", FlowState.On, Uses("contoso_o365")) }, new[] { Reference("contoso_o365", active: false) });

            Assert.Single(findings, f => f.RuleId == "FHRC014");
        }

        [Fact]
        public void Findings_are_sorted_most_severe_first()
        {
            var findings = Run(
                new[] { Flow("Off", FlowState.Off), Flow("Missing", FlowState.On, Uses("contoso_missing")) },
                new ConnectionReferenceInfo[0]);

            Assert.Equal(Severity.Critical, findings.First().Severity);
        }

        [Fact]
        public void A_failing_rule_is_reported_and_does_not_stop_other_rules()
        {
            var engine = new AuditEngine(new IAuditRule[] { new ThrowingRule(), new Core.Audit.Rules.FlowStateRule() });

            var findings = engine.Run(new AuditContext(new[] { Flow("Off", FlowState.Off) }, new ConnectionReferenceInfo[0], true));

            Assert.Contains(findings, f => f.RuleId == "TEST" && f.Status == FindingStatus.NotChecked);
            Assert.Contains(findings, f => f.RuleId == "FHRC005");
        }

        private sealed class ThrowingRule : IAuditRule
        {
            public string RuleId { get { return "TEST"; } }
            public string Title { get { return "Throws"; } }

            public IEnumerable<AuditFinding> Evaluate(AuditContext context)
            {
                throw new InvalidOperationException("boom");
            }
        }
    }
}
