using System;
using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Audit;
using FlowHealthRepairCenter.Core.Dashboard;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Parsing;
using Xunit;

namespace FlowHealthRepairCenter.Tests
{
    public class TriggerTests
    {
        private const string DataverseFlow = @"{
  ""properties"": {
    ""connectionReferences"": {
      ""shared_commondataserviceforapps"": {
        ""runtimeSource"": ""embedded"",
        ""connection"": { ""connectionReferenceLogicalName"": ""new_dataverse"" },
        ""api"": { ""name"": ""shared_commondataserviceforapps"" }
      }
    },
    ""definition"": {
      ""triggers"": {
        ""When_a_row_is_added"": {
          ""type"": ""OpenApiConnectionWebhook"",
          ""inputs"": {
            ""host"": { ""apiId"": ""/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps"", ""operationId"": ""SubscribeWebhookTrigger"", ""connectionName"": ""shared_commondataserviceforapps"" },
            ""parameters"": {
              ""subscriptionRequest/message"": 1,
              ""subscriptionRequest/entityname"": ""annotation"",
              ""subscriptionRequest/scope"": 4,
              ""subscriptionRequest/filterexpression"": ""isdocument eq true""
            }
          },
          ""conditions"": [ { ""expression"": ""@equals(triggerOutputs()?['body/isdocument'], true)"" } ]
        }
      },
      ""actions"": {}
    }
  }
}";

        // ---- Parsing

        [Fact]
        public void Dataverse_trigger_is_read_from_the_definition()
        {
            var result = FlowDefinitionParser.Parse(Guid.NewGuid(), DataverseFlow);

            Assert.True(result.Success);
            Assert.NotNull(result.DataverseTrigger);
            Assert.Equal("annotation", result.DataverseTrigger.TableName);
            Assert.Equal(1, result.DataverseTrigger.Message);
            Assert.Equal(4, result.DataverseTrigger.Scope);
            Assert.Equal("isdocument eq true", result.DataverseTrigger.FilterExpression);
            Assert.True(result.DataverseTrigger.FiresOnCreate);
            Assert.False(result.DataverseTrigger.FiresOnUpdate);
            Assert.Single(result.TriggerConditions);
        }

        [Fact]
        public void Recurrence_flow_has_no_dataverse_trigger_but_keeps_conditions()
        {
            var json = @"{ ""properties"": { ""definition"": { ""triggers"": { ""Recurrence"": { ""type"": ""Recurrence"", ""recurrence"": { ""frequency"": ""Day"", ""interval"": 1 }, ""conditions"": [ { ""expression"": ""@false"" } ] } } } } }";

            var result = FlowDefinitionParser.Parse(Guid.NewGuid(), json);

            Assert.True(result.Success);
            Assert.Null(result.DataverseTrigger);
            Assert.Equal(new[] { "@false" }, result.TriggerConditions);
        }

        [Theory]
        [InlineData("@false", true)]
        [InlineData(" @equals(1, 2) ", true)]
        [InlineData("@equals(true,false)", true)]
        [InlineData("@not(true)", true)]
        [InlineData("@equals(triggerOutputs()?['body/statuscode'], 2)", false)]
        [InlineData("@true", false)]
        [InlineData("", false)]
        public void Constant_false_conditions_are_recognised(string expression, bool expected)
        {
            Assert.Equal(expected, FlowDefinitionParser.IsAlwaysFalse(expression));
        }

        [Fact]
        public void Registration_name_yields_the_flow_id()
        {
            var id = Guid.NewGuid();

            Assert.Equal(id, TriggerRegistrationInfo.ParseFlowId(id.ToString("D") + ":MTA"));
            Assert.Equal(id, TriggerRegistrationInfo.ParseFlowId(id.ToString("D")));
            Assert.Null(TriggerRegistrationInfo.ParseFlowId("Legacy registration"));
            Assert.Null(TriggerRegistrationInfo.ParseFlowId(null));
        }

        [Fact]
        public void Owner_state_flags_unlicensed_and_administrative_but_not_service_accounts()
        {
            Assert.True(new TriggerRegistrationInfo { OwnerIsDisabled = false, OwnerIsLicensed = false, OwnerAccessMode = 1 }.OwnerIsUnlicensedOrAdministrative);
            Assert.True(new TriggerRegistrationInfo { OwnerIsDisabled = false, OwnerIsLicensed = true, OwnerAccessMode = 1 }.OwnerIsUnlicensedOrAdministrative);
            Assert.False(new TriggerRegistrationInfo { OwnerIsDisabled = false, OwnerIsLicensed = true, OwnerAccessMode = 0 }.OwnerIsUnlicensedOrAdministrative);
            Assert.False(new TriggerRegistrationInfo { OwnerIsDisabled = false, OwnerIsLicensed = false, OwnerAccessMode = 4 }.OwnerIsUnlicensedOrAdministrative);
            Assert.False(new TriggerRegistrationInfo { OwnerIsDisabled = false, OwnerIsLicensed = false, OwnerIsApplicationUser = true }.OwnerIsUnlicensedOrAdministrative);
            Assert.False(new TriggerRegistrationInfo { OwnerIsDisabled = true, OwnerIsLicensed = false }.OwnerIsUnlicensedOrAdministrative);
            Assert.Equal("Not licensed, Administrative", new TriggerRegistrationInfo { OwnerIsDisabled = false, OwnerIsLicensed = false, OwnerAccessMode = 1 }.OwnerState);
        }

        // ---- Rules

        private static FlowInventoryItem TriggerFlow(string name, FlowState state = FlowState.On, string table = "annotation", int scope = 4)
        {
            var flow = new FlowInventoryItem
            {
                WorkflowId = Guid.NewGuid(),
                Name = name,
                State = state,
                OwnerName = "Service Account",
                OwnerType = "systemuser",
                OwnerIsDisabled = false,
                OwnerIsLicensed = true,
                OwnerAccessMode = 0,
                DefinitionLoaded = true,
                DataverseTrigger = new DataverseTriggerInfo { TableName = table, Message = 1, Scope = scope }
            };
            flow.Solutions.Add("SampleSolution");
            return flow;
        }

        private static TriggerRegistrationInfo Registration(FlowInventoryItem flow, bool disabled = false, bool licensed = true, int accessMode = 0, string owner = "Trigger Owner")
        {
            return new TriggerRegistrationInfo
            {
                Id = Guid.NewGuid(),
                Name = flow != null ? flow.WorkflowId.ToString("D") + ":MTA" : "old format",
                EntityName = flow != null ? flow.DataverseTrigger.TableName : "annotation",
                Scope = 4,
                OwnerId = Guid.NewGuid(),
                OwnerName = owner,
                OwnerIsDisabled = disabled,
                OwnerIsLicensed = licensed,
                OwnerAccessMode = accessMode,
                WorkflowId = flow != null ? flow.WorkflowId : (Guid?)null,
                ModifiedOn = new DateTime(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc)
            };
        }

        private static IReadOnlyList<AuditFinding> Audit(IEnumerable<FlowInventoryItem> flows, IEnumerable<TriggerRegistrationInfo> registrations, bool registrationsChecked = true)
        {
            var context = new AuditContext(flows.ToList(), new List<ConnectionReferenceInfo>(), true)
            {
                TriggerRegistrations = registrations.ToList(),
                TriggerRegistrationsChecked = registrationsChecked
            };
            return AuditEngine.CreateDefault().Run(context);
        }

        [Fact]
        public void Healthy_registration_gives_no_trigger_findings()
        {
            var flow = TriggerFlow("Handle new notes");
            var findings = Audit(new[] { flow }, new[] { Registration(flow, owner: "Service Account") });

            Assert.DoesNotContain(findings, f => f.RuleId.CompareTo("FHRC016") >= 0 && f.RuleId.CompareTo("FHRC022") <= 0);
        }

        [Fact]
        public void Unlicensed_administrative_registration_owner_is_high()
        {
            var flow = TriggerFlow("Handle new notes");
            var findings = Audit(new[] { flow }, new[] { Registration(flow, licensed: false, accessMode: 1) });

            var finding = Assert.Single(findings, f => f.RuleId == "FHRC018");
            Assert.Equal(Severity.High, finding.Severity);
            Assert.Equal("Trigger Owner", finding.Evidence["registrationOwner"]);
            Assert.Equal("Not licensed, Administrative", finding.Evidence["ownerState"]);
            Assert.Equal("2026-01-15", finding.Evidence["registeredOn"]);
        }

        [Fact]
        public void Disabled_registration_owner_is_critical_even_when_flow_owner_is_fine()
        {
            var flow = TriggerFlow("Handle new notes");
            var findings = Audit(new[] { flow }, new[] { Registration(flow, disabled: true) });

            Assert.Equal(Severity.Critical, Assert.Single(findings, f => f.RuleId == "FHRC017").Severity);
            Assert.DoesNotContain(findings, f => f.RuleId == "FHRC006");
        }

        [Fact]
        public void On_flow_without_registration_is_critical()
        {
            var flow = TriggerFlow("Handle new notes");
            var finding = Assert.Single(Audit(new[] { flow }, new TriggerRegistrationInfo[0]), f => f.RuleId == "FHRC016");

            Assert.Equal(Severity.Critical, finding.Severity);
            Assert.Equal(FindingStatus.Confirmed, finding.Status);
        }

        [Fact]
        public void Missing_registration_is_only_a_warning_when_unlinked_registrations_exist_on_the_table()
        {
            var flow = TriggerFlow("Handle new notes");
            var finding = Assert.Single(Audit(new[] { flow }, new[] { Registration(null) }), f => f.RuleId == "FHRC016");

            Assert.Equal(Severity.Warning, finding.Severity);
            Assert.Equal(FindingStatus.Unverified, finding.Status);
        }

        [Fact]
        public void Off_flows_and_unchecked_registrations_are_not_reported()
        {
            var off = TriggerFlow("Off flow", FlowState.Off);
            Assert.DoesNotContain(Audit(new[] { off }, new[] { Registration(off, disabled: true) }), f => f.RuleId == "FHRC016" || f.RuleId == "FHRC017");

            var on = TriggerFlow("On flow");
            Assert.DoesNotContain(Audit(new[] { on }, new TriggerRegistrationInfo[0], registrationsChecked: false), f => f.RuleId == "FHRC016");
        }

        [Fact]
        public void Two_registrations_for_one_flow_are_duplicates()
        {
            var flow = TriggerFlow("Handle new notes");
            var findings = Audit(new[] { flow }, new[] { Registration(flow), Registration(flow, owner: "Second Owner") });

            Assert.Single(findings, f => f.RuleId == "FHRC019");
        }

        [Fact]
        public void User_scope_and_always_false_conditions_are_reported()
        {
            var userScoped = TriggerFlow("Mine only", scope: 1);
            var neverRuns = TriggerFlow("Never runs");
            neverRuns.TriggerConditions.Add("@false");

            var findings = Audit(new[] { userScoped, neverRuns }, new[] { Registration(userScoped), Registration(neverRuns) });

            Assert.Equal(Severity.Info, Assert.Single(findings, f => f.RuleId == "FHRC020").Severity);
            Assert.Equal(neverRuns.WorkflowId, Assert.Single(findings, f => f.RuleId == "FHRC021").WorkflowId);
        }

        [Fact]
        public void Unlicensed_flow_owner_is_a_warning_but_service_accounts_are_not()
        {
            var unlicensed = TriggerFlow("Owner without licence");
            unlicensed.OwnerIsLicensed = false;
            var service = TriggerFlow("Non-interactive owner");
            service.OwnerIsLicensed = false;
            service.OwnerAccessMode = 4;

            var findings = Audit(new[] { unlicensed, service }, new[] { Registration(unlicensed), Registration(service) });

            var finding = Assert.Single(findings, f => f.RuleId == "FHRC022");
            Assert.Equal(unlicensed.WorkflowId, finding.WorkflowId);
        }

        // ---- Silent flows

        private static DashboardData Dashboard(DashboardFlow flow, int runs = 0)
        {
            var now = DateTime.UtcNow;
            var data = new DashboardData
            {
                RunsAvailable = true,
                RunSource = SilentFlowDetector.DataverseRunSource,
                FromUtc = now.AddDays(-7),
                ToUtc = now
            };
            data.Flows.Add(flow);
            if (runs > 0)
            {
                data.PerFlow.Add(new FlowRunSummary { WorkflowId = flow.WorkflowId, Runs = runs, Succeeded = runs });
            }
            return data;
        }

        private static DashboardFlow OnFlow(Guid id, DateTime? modified = null)
        {
            return new DashboardFlow { WorkflowId = id, Name = "Handle new notes", State = FlowState.On, ModifiedOn = modified ?? DateTime.UtcNow.AddDays(-60) };
        }

        private static SilentFlowCandidate Candidate(Guid id, int message = 1, bool filter = false, bool inSolution = true)
        {
            return new SilentFlowCandidate { WorkflowId = id, TableName = "annotation", Message = message, Scope = 4, HasRowFilter = filter, InSolution = inSolution };
        }

        [Fact]
        public void On_flow_without_runs_while_rows_were_created_is_silent()
        {
            var id = Guid.NewGuid();
            var data = Dashboard(OnFlow(id));
            string table = null;
            bool? changes = null;

            SilentFlowDetector.Detect(data, new[] { Candidate(id) }, (t, c, since) =>
            {
                table = t;
                changes = c;
                return new TableRowCount { Rows = 312 };
            });

            var silent = Assert.Single(data.SilentFlows);
            Assert.Equal(312, silent.Rows);
            Assert.Equal("new", silent.RowKind);
            Assert.Equal("annotation", table);
            Assert.False(changes.Value);
            Assert.False(silent.Approximate);
            Assert.Contains("312 new row(s)", silent.Describe());
        }

        [Fact]
        public void Flows_with_runs_or_quiet_tables_are_not_silent()
        {
            var id = Guid.NewGuid();
            var withRuns = Dashboard(OnFlow(id), runs: 5);
            SilentFlowDetector.Detect(withRuns, new[] { Candidate(id) }, (t, c, s) => new TableRowCount { Rows = 100 });
            Assert.Empty(withRuns.SilentFlows);

            var quiet = Dashboard(OnFlow(id));
            SilentFlowDetector.Detect(quiet, new[] { Candidate(id) }, (t, c, s) => new TableRowCount { Rows = 0 });
            Assert.Empty(quiet.SilentFlows);
        }

        [Fact]
        public void Flows_outside_solutions_and_delete_triggers_are_skipped()
        {
            var id = Guid.NewGuid();
            var calls = 0;
            Func<string, bool, DateTime, TableRowCount> count = (t, c, s) => { calls++; return new TableRowCount { Rows = 10 }; };

            var data = Dashboard(OnFlow(id));
            SilentFlowDetector.Detect(data, new[] { Candidate(id, inSolution: false), Candidate(id, message: 2) }, count);

            Assert.Empty(data.SilentFlows);
            Assert.Equal(0, calls);
        }

        [Fact]
        public void Recently_changed_flows_are_counted_from_their_change_and_brand_new_ones_skipped()
        {
            var id = Guid.NewGuid();
            var modified = DateTime.UtcNow.AddDays(-2);
            DateTime? since = null;
            var data = Dashboard(OnFlow(id, modified));
            SilentFlowDetector.Detect(data, new[] { Candidate(id, message: 3) }, (t, c, s) => { since = s; return new TableRowCount { Rows = 4 }; });

            Assert.Equal(modified, since.Value);
            Assert.Equal("new or changed", Assert.Single(data.SilentFlows).RowKind);

            var fresh = Dashboard(OnFlow(id, DateTime.UtcNow.AddMinutes(-20)));
            SilentFlowDetector.Detect(fresh, new[] { Candidate(id) }, (t, c, s) => new TableRowCount { Rows = 4 });
            Assert.Empty(fresh.SilentFlows);
        }

        [Fact]
        public void Silent_check_needs_complete_dataverse_run_history()
        {
            var id = Guid.NewGuid();
            var data = Dashboard(OnFlow(id));
            data.RunSource = "Power Automate API (sample)";
            SilentFlowDetector.Detect(data, new[] { Candidate(id) }, (t, c, s) => new TableRowCount { Rows = 4 });
            Assert.Empty(data.SilentFlows);
            Assert.Contains("FlowRun", data.SilentCheckNote);

            var truncated = Dashboard(OnFlow(id));
            truncated.Truncated = true;
            SilentFlowDetector.Detect(truncated, new[] { Candidate(id) }, (t, c, s) => new TableRowCount { Rows = 4 });
            Assert.Empty(truncated.SilentFlows);

            var noAudit = Dashboard(OnFlow(id));
            SilentFlowDetector.Detect(noAudit, null, (t, c, s) => new TableRowCount { Rows = 4 });
            Assert.Contains("run an audit", noAudit.SilentCheckNote);
        }

        [Fact]
        public void Silent_flow_with_trigger_owner_problem_is_one_critical_attention_item()
        {
            var flow = TriggerFlow("Handle new notes");
            var findings = Audit(new[] { flow }, new[] { Registration(flow, licensed: false, accessMode: 1) });
            var audit = new AuditSnapshot("DEV", "https://dev.crm.dynamics.com", "All cloud flows", "test", new[] { flow }, new List<ConnectionReferenceInfo>(), findings);

            var data = Dashboard(OnFlow(flow.WorkflowId));
            SilentFlowDetector.Detect(data, new[] { SilentFlowCandidate.From(flow) }, (t, c, s) => new TableRowCount { Rows = 12 });

            var item = Assert.Single(AttentionBuilder.Build(data, audit));
            Assert.Equal(AttentionLevel.Critical, item.Level);
            Assert.StartsWith("Not triggering:", item.Problem);
            Assert.Contains("12 new row(s)", item.Explanation);
            Assert.Contains("Trigger Owner", item.Explanation);
        }

        [Fact]
        public void Silent_flow_without_known_cause_is_high_and_trigger_finding_alone_is_listed()
        {
            var silentFlow = TriggerFlow("Silent");
            var data = Dashboard(OnFlow(silentFlow.WorkflowId));
            SilentFlowDetector.Detect(data, new[] { SilentFlowCandidate.From(silentFlow) }, (t, c, s) => new TableRowCount { Rows = 3 });

            var silent = Assert.Single(AttentionBuilder.Build(data, null));
            Assert.Equal(AttentionLevel.High, silent.Level);
            Assert.Equal("On, but not triggering", silent.Problem);

            var flow = TriggerFlow("Disabled trigger owner");
            var findings = Audit(new[] { flow }, new[] { Registration(flow, disabled: true) });
            var audit = new AuditSnapshot("DEV", "https://dev.crm.dynamics.com", "All cloud flows", "test", new[] { flow }, new List<ConnectionReferenceInfo>(), findings);
            var quiet = Dashboard(OnFlow(flow.WorkflowId), runs: 0);

            var item = Assert.Single(AttentionBuilder.Build(quiet, audit));
            Assert.Equal(AttentionLevel.Critical, item.Level);
            Assert.Equal("Trigger owned by a disabled user", item.Problem);
        }
    }
}
