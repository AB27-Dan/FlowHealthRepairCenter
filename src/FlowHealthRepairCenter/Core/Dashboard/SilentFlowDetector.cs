using System;
using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Dashboard
{
    /// <summary>
    /// Finds "silent" flows: On, with a Dataverse trigger, no runs in the period, while the table the
    /// trigger watches got new (or changed) rows. That symptom catches every "On but never runs" cause:
    /// trigger registration owner, missing registration, trigger conditions, bypassed events.
    /// </summary>
    public static class SilentFlowDetector
    {
        public const string DataverseRunSource = "Dataverse FlowRun table";

        /// <summary>Flows turned on or changed less than this long ago are not judged yet.</summary>
        private static readonly TimeSpan MinimumObservation = TimeSpan.FromHours(2);

        /// <param name="countRows">(table, includeChanges, sinceUtc) -> row count, or null when the table can't be counted.</param>
        /// <param name="maxTables">Upper bound on count queries, to keep the dashboard fast.</param>
        public static void Detect(
            DashboardData data,
            IList<SilentFlowCandidate> candidates,
            Func<string, bool, DateTime, TableRowCount> countRows,
            int maxTables = 40)
        {
            if (data == null) throw new ArgumentNullException("data");
            if (countRows == null) throw new ArgumentNullException("countRows");

            data.SilentFlows.Clear();
            if (candidates == null || candidates.Count == 0)
            {
                data.SilentCheckNote = "Silent-flow check: run an audit of this scope first (it reads each flow's trigger).";
                return;
            }

            if (!data.RunsAvailable || !string.Equals(data.RunSource, DataverseRunSource, StringComparison.Ordinal))
            {
                data.SilentCheckNote = "Silent-flow check skipped: it needs run history from the Dataverse FlowRun table.";
                return;
            }

            if (data.Truncated)
            {
                data.SilentCheckNote = "Silent-flow check skipped: not every run was read (shorten the period).";
                return;
            }

            var flows = data.Flows.GroupBy(f => f.WorkflowId).ToDictionary(g => g.Key, g => g.First());
            var runs = data.PerFlow.GroupBy(p => p.WorkflowId).ToDictionary(g => g.Key, g => g.Sum(p => p.Runs));
            var cache = new Dictionary<string, TableRowCount>(StringComparer.OrdinalIgnoreCase);
            var queries = 0;
            var checkedFlows = 0;

            foreach (var candidate in candidates.Where(c => c != null && c.InSolution && !string.IsNullOrEmpty(c.TableName)))
            {
                DashboardFlow flow;
                if (!flows.TryGetValue(candidate.WorkflowId, out flow) || flow.State != FlowState.On)
                {
                    continue;
                }

                int count;
                if (runs.TryGetValue(candidate.WorkflowId, out count) && count > 0)
                {
                    continue;
                }

                var onCreate = candidate.Message == 1 || candidate.Message == 4 || candidate.Message == 5 || candidate.Message == 7;
                var onUpdate = candidate.Message == 3 || candidate.Message == 4 || candidate.Message == 6 || candidate.Message == 7;
                if (!onCreate && !onUpdate)
                {
                    continue; // Delete-only triggers can't be checked by counting rows.
                }

                var since = data.FromUtc;
                if (flow.ModifiedOn.HasValue && flow.ModifiedOn.Value.ToUniversalTime() > since)
                {
                    since = flow.ModifiedOn.Value.ToUniversalTime();
                }

                if (data.ToUtc - since < MinimumObservation)
                {
                    continue;
                }

                var key = string.Format("{0}|{1}|{2:O}", candidate.TableName, onUpdate, since);
                TableRowCount rows;
                if (!cache.TryGetValue(key, out rows))
                {
                    if (queries >= maxTables)
                    {
                        continue;
                    }

                    queries++;
                    rows = countRows(candidate.TableName, onUpdate, since);
                    cache[key] = rows;
                }

                checkedFlows++;
                if (rows == null || rows.Rows <= 0)
                {
                    continue;
                }

                data.SilentFlows.Add(new SilentFlowInfo
                {
                    WorkflowId = candidate.WorkflowId,
                    TableName = candidate.TableName,
                    SinceUtc = since,
                    Rows = rows.Rows,
                    AtLeast = rows.AtLeast,
                    RowKind = onUpdate ? "new or changed" : "new",
                    Approximate = candidate.HasRowFilter || candidate.Scope == 1
                });
            }

            data.SilentCheckNote = string.Format(
                "Silent-flow check: {0} On flow(s) without runs checked against their table; {1} look silent.",
                checkedFlows, data.SilentFlows.Count);
        }
    }
}
