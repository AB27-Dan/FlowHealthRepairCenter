using System;
using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Dashboard
{
    public enum AttentionLevel
    {
        Review = 0,
        Warning = 1,
        High = 2,
        Critical = 3
    }

    /// <summary>One flow that needs someone to look at it, in plain language.</summary>
    public sealed class AttentionItem
    {
        public AttentionItem()
        {
            OtherProblems = new List<string>();
        }

        public Guid WorkflowId { get; set; }
        public string FlowName { get; set; }
        public FlowState State { get; set; }
        public AttentionLevel Level { get; set; }

        /// <summary>Short label, e.g. "Suspended by data policy", "Failing", "Connection problem".</summary>
        public string Problem { get; set; }

        public string Explanation { get; set; }
        public string WhatToDo { get; set; }

        /// <summary>Last error, run counts or audit evidence.</summary>
        public string Evidence { get; set; }

        public DateTime? LastFailureUtc { get; set; }
        public int FailedRuns { get; set; }
        public int Runs { get; set; }

        /// <summary>Lower-priority problems on the same flow.</summary>
        public List<string> OtherProblems { get; private set; }
    }

    /// <summary>
    /// Decides which flows need attention by combining flow state (on/off/suspended and why),
    /// recent run results, and - when available - the last audit of the same scope.
    /// One row per flow, showing its most serious problem.
    /// </summary>
    public static class AttentionBuilder
    {
        /// <summary>Audit rules that mean the flow cannot connect. Their flows are "connection problems".</summary>
        private static readonly HashSet<string> ConnectionRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FHRC001", "FHRC002", "FHRC003", "FHRC004", "FHRC014"
        };

        /// <summary>Audit rules that explain why an On flow doesn't start (FLOW-ISSUES section 6).</summary>
        private static readonly HashSet<string> TriggerRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FHRC016", "FHRC017", "FHRC018", "FHRC021"
        };

        public static List<AttentionItem> Build(DashboardData data, AuditSnapshot audit)
        {
            if (data == null) throw new ArgumentNullException("data");

            var runsByFlow = data.PerFlow.GroupBy(p => p.WorkflowId).ToDictionary(g => g.Key, g => g.First());
            var silentByFlow = data.SilentFlows.GroupBy(s => s.WorkflowId).ToDictionary(g => g.Key, g => g.First());
            var findingsByFlow = audit == null
                ? new Dictionary<Guid, List<AuditFinding>>()
                : audit.Findings.Where(f => f.WorkflowId.HasValue).GroupBy(f => f.WorkflowId.Value).ToDictionary(g => g.Key, g => g.ToList());

            var items = new List<AttentionItem>();
            foreach (var flow in data.Flows)
            {
                FlowRunSummary runs;
                runsByFlow.TryGetValue(flow.WorkflowId, out runs);
                List<AuditFinding> findings;
                findingsByFlow.TryGetValue(flow.WorkflowId, out findings);

                var candidates = new List<AttentionItem>();
                AddSuspended(flow, candidates);
                AddRunProblems(flow, runs, candidates);
                AddConnectionProblems(flow, findings, candidates);
                AddOwnerProblem(flow, candidates);
                SilentFlowInfo silent;
                silentByFlow.TryGetValue(flow.WorkflowId, out silent);
                AddTriggerProblems(flow, findings, silent, candidates);

                if (candidates.Count == 0)
                {
                    continue;
                }

                var ordered = candidates.OrderByDescending(c => c.Level).ToList();
                var primary = ordered[0];
                primary.WorkflowId = flow.WorkflowId;
                primary.FlowName = flow.Name;
                primary.State = flow.State;
                if (runs != null)
                {
                    primary.Runs = runs.Runs;
                    primary.FailedRuns = runs.Failed;
                    primary.LastFailureUtc = runs.LastFailureUtc;
                }

                foreach (var other in ordered.Skip(1))
                {
                    primary.OtherProblems.Add(other.Problem);
                }

                items.Add(primary);
            }

            return items
                .OrderByDescending(i => i.Level)
                .ThenByDescending(i => i.FailedRuns)
                .ThenBy(i => i.FlowName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void AddSuspended(DashboardFlow flow, List<AttentionItem> items)
        {
            if (flow.State != FlowState.Suspended)
            {
                return;
            }

            if (flow.SuspendedByDataPolicy)
            {
                items.Add(new AttentionItem
                {
                    Level = AttentionLevel.Critical,
                    Problem = "Suspended by a data policy (DLP)",
                    Explanation = "An admin data policy blocks a connector (or a combination of connectors) this flow uses. It won't run until the policy or the flow changes.",
                    WhatToDo = "Check the data policies in the Power Platform admin center, or remove the blocked connector from the flow, then turn it on.",
                    Evidence = flow.SuspensionReason
                });
                return;
            }

            items.Add(new AttentionItem
            {
                Level = AttentionLevel.Critical,
                Problem = "Suspended by Power Automate",
                Explanation = "Power Automate stopped this flow automatically - usually after repeated failures, 14 days of throttling, or a licence problem.",
                WhatToDo = "Open the flow, fix the cause shown in its details or last failed run, then turn it on.",
                Evidence = flow.SuspensionReason
            });
        }

        private static void AddRunProblems(DashboardFlow flow, FlowRunSummary runs, List<AttentionItem> items)
        {
            if (runs == null || runs.Failed == 0)
            {
                return;
            }

            var error = ErrorCatalog.Explain(runs.LastErrorCode, runs.LastErrorMessage);
            var counts = string.Format("{0} of {1} runs failed", runs.Failed, runs.Runs);
            var evidence = counts + (string.IsNullOrEmpty(error.Detail) ? string.Empty : ". Last error: " + error.Detail);

            if (flow.State == FlowState.Off)
            {
                items.Add(new AttentionItem
                {
                    Level = AttentionLevel.High,
                    Problem = "Turned off after failures",
                    Explanation = "This flow was failing and is now off. Power Automate turns off flows that keep failing for 14 days; someone may also have turned it off. Last error: " + error.Title.ToLowerInvariant() + ".",
                    WhatToDo = error.WhatToDo + " Then turn the flow on.",
                    Evidence = evidence
                });
                return;
            }

            var lastFailed = runs.LastOutcome == RunOutcome.Failed;
            var mostlyFailing = runs.Runs > 0 && runs.Failed * 2 >= runs.Runs;
            items.Add(new AttentionItem
            {
                Level = lastFailed ? (mostlyFailing || error.IsConnectionProblem ? AttentionLevel.Critical : AttentionLevel.High) : AttentionLevel.Warning,
                Problem = lastFailed ? "Failing: " + error.Title.ToLowerInvariant() : "Failed recently (last run OK)",
                Explanation = lastFailed
                    ? error.Explanation + (mostlyFailing ? " Most runs fail; if this continues for 14 days Power Automate turns the flow off." : string.Empty)
                    : "Some runs failed but the latest run succeeded. Last error: " + error.Title.ToLowerInvariant() + ".",
                WhatToDo = error.WhatToDo,
                Evidence = evidence
            });
        }

        private static void AddConnectionProblems(DashboardFlow flow, List<AuditFinding> findings, List<AttentionItem> items)
        {
            if (findings == null)
            {
                return;
            }

            var connection = findings
                .Where(f => ConnectionRules.Contains(f.RuleId ?? string.Empty))
                .OrderByDescending(f => f.Severity)
                .FirstOrDefault();

            if (connection == null)
            {
                return;
            }

            var on = flow.State == FlowState.On;
            items.Add(new AttentionItem
            {
                Level = on ? AttentionLevel.Critical : AttentionLevel.High,
                Problem = "Connection problem: " + (connection.Title ?? connection.RuleId).ToLowerInvariant(),
                Explanation = connection.Description + (on ? string.Empty : " The flow is not on, but it will fail when it is turned on."),
                WhatToDo = connection.RecommendedAction,
                Evidence = string.Format("{0} ({1})", connection.RuleId, connection.ConnectionReferenceLogicalName)
            });
        }

        /// <summary>
        /// "On but not triggering": trigger findings from the audit and/or the silent-flow signal.
        /// When both are present they are shown as one Critical item: the symptom plus its likely cause.
        /// </summary>
        private static void AddTriggerProblems(DashboardFlow flow, List<AuditFinding> findings, SilentFlowInfo silent, List<AttentionItem> items)
        {
            if (flow.State != FlowState.On)
            {
                return;
            }

            var cause = findings == null
                ? null
                : findings
                    .Where(f => TriggerRules.Contains(f.RuleId ?? string.Empty) && f.Severity >= Severity.High)
                    .OrderByDescending(f => f.Severity)
                    .FirstOrDefault();

            if (silent != null)
            {
                items.Add(new AttentionItem
                {
                    Level = cause != null ? AttentionLevel.Critical : (silent.Approximate ? AttentionLevel.Warning : AttentionLevel.High),
                    Problem = cause != null
                        ? "Not triggering: " + (cause.Title ?? cause.RuleId).ToLowerInvariant()
                        : "On, but not triggering",
                    Explanation = cause != null
                        ? silent.Describe() + " Likely cause: " + cause.Description
                        : silent.Describe() + " The flow is On but Dataverse isn't starting it. Check its trigger registration owner (Triggers tab), trigger conditions and row filter.",
                    WhatToDo = cause != null
                        ? cause.RecommendedAction
                        : "Run an audit to check the trigger registration. If nothing is found, turn the flow off and on as an active, licensed account and test with a new row.",
                    Evidence = cause != null ? cause.RuleId + ": " + string.Join("; ", cause.Evidence.Select(kv => kv.Key + " = " + kv.Value)) : silent.Describe()
                });
                return;
            }

            if (cause == null)
            {
                return;
            }

            items.Add(new AttentionItem
            {
                Level = cause.Severity == Severity.Critical ? AttentionLevel.Critical : AttentionLevel.High,
                Problem = cause.Title,
                Explanation = cause.Description,
                WhatToDo = cause.RecommendedAction,
                Evidence = cause.RuleId + ": " + string.Join("; ", cause.Evidence.Select(kv => kv.Key + " = " + kv.Value))
            });
        }

        private static void AddOwnerProblem(DashboardFlow flow, List<AttentionItem> items)
        {
            if (flow.OwnerIsDisabled != true || flow.State != FlowState.On)
            {
                return;
            }

            items.Add(new AttentionItem
            {
                Level = AttentionLevel.Warning,
                Problem = "Owner account is disabled",
                Explanation = string.Format("The owner ({0}) is disabled, typically because they left. The flow can stop when their licence or connections are removed.", flow.OwnerName),
                WhatToDo = "Change the owner to a service account or application user and check its connections.",
                Evidence = "Owner disabled"
            });
        }
    }
}
