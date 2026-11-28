using System;
using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Dashboard
{
    /// <summary>
    /// Turns raw run records into dashboard statistics. Pure and deterministic, so it is unit tested.
    /// </summary>
    public static class RunStatisticsBuilder
    {
        public const int RecentFailureCount = 50;
        public const int MaxErrorMessageLength = 600;

        /// <summary>
        /// Maps the status text of the FlowRun table ("Succeeded", "Success", "Failed", "Cancelled",
        /// "Canceled", "Running"...) or the Power Automate API to an outcome.
        /// </summary>
        public static RunOutcome Normalize(string status)
        {
            if (string.IsNullOrWhiteSpace(status)) return RunOutcome.Other;

            var value = status.Trim();
            if (value.StartsWith("Succe", StringComparison.OrdinalIgnoreCase)) return RunOutcome.Succeeded;
            if (value.StartsWith("Fail", StringComparison.OrdinalIgnoreCase) || value.Equals("TimedOut", StringComparison.OrdinalIgnoreCase)) return RunOutcome.Failed;
            if (value.StartsWith("Cancel", StringComparison.OrdinalIgnoreCase) || value.StartsWith("Abort", StringComparison.OrdinalIgnoreCase)) return RunOutcome.Cancelled;
            if (value.StartsWith("Run", StringComparison.OrdinalIgnoreCase) || value.StartsWith("Wait", StringComparison.OrdinalIgnoreCase)) return RunOutcome.Running;
            return RunOutcome.Other;
        }

        /// <param name="flowNames">Flow name by workflow id; runs of flows not in this map are ignored when <paramref name="restrictToKnownFlows"/> is true.</param>
        public static void Fill(
            DashboardData data,
            IEnumerable<RunRecord> runs,
            IDictionary<Guid, string> flowNames,
            DateTime fromUtc,
            DateTime toUtc,
            bool restrictToKnownFlows)
        {
            if (data == null) throw new ArgumentNullException("data");

            data.FromUtc = fromUtc;
            data.ToUtc = toUtc;

            var selected = (runs ?? Enumerable.Empty<RunRecord>())
                .Where(r => r.StartUtc.HasValue && r.StartUtc.Value >= fromUtc && r.StartUtc.Value <= toUtc)
                .Where(r => !restrictToKnownFlows || (r.WorkflowId.HasValue && flowNames.ContainsKey(r.WorkflowId.Value)))
                .Select(r => new { Run = r, Outcome = Normalize(r.Status) })
                .ToList();

            data.TotalRuns = selected.Count;
            data.Succeeded = selected.Count(r => r.Outcome == RunOutcome.Succeeded);
            data.Failed = selected.Count(r => r.Outcome == RunOutcome.Failed);
            data.Cancelled = selected.Count(r => r.Outcome == RunOutcome.Cancelled);
            data.Other = data.TotalRuns - data.Succeeded - data.Failed - data.Cancelled;

            // One bucket per local calendar day (per hour for periods up to 36 hours), including empty
            // buckets, so the time axis is honest.
            data.Days.Clear();
            data.HourlyBuckets = (toUtc - fromUtc) <= TimeSpan.FromHours(36);
            Func<DateTime, DateTime> bucketOf = utc =>
            {
                var local = utc.ToLocalTime();
                return data.HourlyBuckets ? new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0) : local.Date;
            };
            var step = data.HourlyBuckets ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1);
            var firstDay = bucketOf(fromUtc);
            var lastDay = bucketOf(toUtc);
            var byDay = selected.GroupBy(r => bucketOf(r.Run.StartUtc.Value)).ToDictionary(g => g.Key, g => g.ToList());
            for (var day = firstDay; day <= lastDay; day = day.Add(step))
            {
                var bucket = new DailyRunCount { Day = day };
                if (byDay.ContainsKey(day))
                {
                    foreach (var r in byDay[day])
                    {
                        switch (r.Outcome)
                        {
                            case RunOutcome.Succeeded: bucket.Succeeded++; break;
                            case RunOutcome.Failed: bucket.Failed++; break;
                            case RunOutcome.Cancelled: bucket.Cancelled++; break;
                            default: bucket.Other++; break;
                        }
                    }
                }
                data.Days.Add(bucket);
            }

            data.PerFlow.Clear();
            foreach (var group in selected.Where(r => r.Run.WorkflowId.HasValue).GroupBy(r => r.Run.WorkflowId.Value))
            {
                var ordered = group.OrderByDescending(r => r.Run.StartUtc.Value).ToList();
                var lastFailure = ordered.FirstOrDefault(r => r.Outcome == RunOutcome.Failed);
                string name;
                flowNames.TryGetValue(group.Key, out name);

                data.PerFlow.Add(new FlowRunSummary
                {
                    WorkflowId = group.Key,
                    FlowName = name ?? group.Key.ToString("D"),
                    Runs = ordered.Count,
                    Succeeded = ordered.Count(r => r.Outcome == RunOutcome.Succeeded),
                    Failed = ordered.Count(r => r.Outcome == RunOutcome.Failed),
                    Cancelled = ordered.Count(r => r.Outcome == RunOutcome.Cancelled),
                    LastRunUtc = ordered[0].Run.StartUtc,
                    LastOutcome = ordered[0].Outcome,
                    LastFailureUtc = lastFailure != null ? lastFailure.Run.StartUtc : null,
                    LastErrorCode = lastFailure != null ? lastFailure.Run.ErrorCode : null,
                    LastErrorMessage = lastFailure != null ? Trim(lastFailure.Run.ErrorMessage) : null
                });
            }

            data.PerFlow.Sort((a, b) =>
            {
                var byFailed = b.Failed.CompareTo(a.Failed);
                return byFailed != 0 ? byFailed : string.Compare(a.FlowName, b.FlowName, StringComparison.OrdinalIgnoreCase);
            });
            data.FlowsWithFailures = data.PerFlow.Count(f => f.Failed > 0);

            data.RecentFailures.Clear();
            data.RecentFailures.AddRange(selected
                .Where(r => r.Outcome == RunOutcome.Failed)
                .OrderByDescending(r => r.Run.StartUtc.Value)
                .Take(RecentFailureCount)
                .Select(r =>
                {
                    string name = null;
                    if (r.Run.WorkflowId.HasValue) flowNames.TryGetValue(r.Run.WorkflowId.Value, out name);
                    return new RunFailure
                    {
                        WorkflowId = r.Run.WorkflowId,
                        FlowName = name ?? (r.Run.WorkflowId.HasValue ? r.Run.WorkflowId.Value.ToString("D") : "(unknown flow)"),
                        RunName = r.Run.RunName,
                        StartUtc = r.Run.StartUtc,
                        ErrorCode = r.Run.ErrorCode,
                        ErrorMessage = Trim(r.Run.ErrorMessage)
                    };
                }));

            data.RunsAvailable = true;
        }

        internal static string Trim(string message)
        {
            if (string.IsNullOrEmpty(message)) return message;
            var single = message.Replace("\r", " ").Replace("\n", " ").Trim();
            return single.Length <= MaxErrorMessageLength ? single : single.Substring(0, MaxErrorMessageLength) + "...";
        }
    }
}
