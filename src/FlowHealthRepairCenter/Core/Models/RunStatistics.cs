using System;
using System.Collections.Generic;

namespace FlowHealthRepairCenter.Core.Models
{
    public enum RunOutcome
    {
        Succeeded,
        Failed,
        Cancelled,
        Running,
        Other
    }

    /// <summary>One flow run, from the Dataverse FlowRun table or the Power Automate API.</summary>
    public sealed class RunRecord
    {
        public Guid? WorkflowId { get; set; }
        public string RunName { get; set; }
        public DateTime? StartUtc { get; set; }
        public DateTime? EndUtc { get; set; }
        public string Status { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
        public long? DurationMs { get; set; }
    }

    public sealed class DailyRunCount
    {
        public DateTime Day { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public int Cancelled { get; set; }
        public int Other { get; set; }

        public int Total
        {
            get { return Succeeded + Failed + Cancelled + Other; }
        }
    }

    public sealed class FlowRunSummary
    {
        public Guid WorkflowId { get; set; }
        public string FlowName { get; set; }
        public int Runs { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public int Cancelled { get; set; }
        public DateTime? LastRunUtc { get; set; }
        public RunOutcome? LastOutcome { get; set; }
        public DateTime? LastFailureUtc { get; set; }
        public string LastErrorCode { get; set; }
        public string LastErrorMessage { get; set; }
    }

    public sealed class RunFailure
    {
        public Guid? WorkflowId { get; set; }
        public string FlowName { get; set; }
        public string RunName { get; set; }
        public DateTime? StartUtc { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>A cloud flow as the dashboard needs it (state, why it is suspended, owner).</summary>
    public sealed class DashboardFlow
    {
        public Guid WorkflowId { get; set; }
        public string Name { get; set; }
        public FlowState State { get; set; }
        public int? StatusCode { get; set; }

        /// <summary>workflow.suspensionreasondetails, when Power Automate recorded one.</summary>
        public string SuspensionReason { get; set; }

        public string OwnerName { get; set; }
        public bool? OwnerIsDisabled { get; set; }
        public DateTime? ModifiedOn { get; set; }

        /// <summary>workflow statuscode 3 = CompanyDLPViolation (suspended by a data policy).</summary>
        public bool SuspendedByDataPolicy
        {
            get { return State == FlowState.Suspended && StatusCode == 3; }
        }
    }

    /// <summary>Everything the dashboard shows. Built by <see cref="Dashboard.RunStatisticsBuilder"/>.</summary>
    public sealed class DashboardData
    {
        public DashboardData()
        {
            Days = new List<DailyRunCount>();
            PerFlow = new List<FlowRunSummary>();
            RecentFailures = new List<RunFailure>();
            Flows = new List<DashboardFlow>();
            SilentFlows = new List<SilentFlowInfo>();
            RefreshedUtc = DateTime.UtcNow;
        }

        public DateTime RefreshedUtc { get; set; }
        public DateTime FromUtc { get; set; }
        public DateTime ToUtc { get; set; }
        public string ScopeDescription { get; set; }

        // Flow inventory (from Dataverse, no sign-in needed)
        public int FlowsTotal { get; set; }
        public int FlowsOn { get; set; }
        public int FlowsOff { get; set; }
        public int FlowsSuspended { get; set; }

        public List<DashboardFlow> Flows { get; private set; }

        // Run history
        public bool RunsAvailable { get; set; }

        /// <summary>"Dataverse FlowRun table", "Power Automate API (sampled)" or why runs are missing.</summary>
        public string RunSource { get; set; }
        public string RunSourceNote { get; set; }

        /// <summary>True when the row limit was reached; counts are then a lower bound.</summary>
        public bool Truncated { get; set; }

        public int TotalRuns { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public int Cancelled { get; set; }
        public int Other { get; set; }

        /// <summary>Buckets in <see cref="Days"/> are hours (short periods) instead of days.</summary>
        public bool HourlyBuckets { get; set; }

        public List<DailyRunCount> Days { get; private set; }
        public List<FlowRunSummary> PerFlow { get; private set; }
        public List<RunFailure> RecentFailures { get; private set; }

        /// <summary>Succeeded / (Succeeded + Failed); cancelled and running runs are excluded. Null when nothing finished.</summary>
        public double? SuccessRate
        {
            get
            {
                var finished = Succeeded + Failed;
                return finished == 0 ? (double?)null : (double)Succeeded / finished;
            }
        }

        public int FlowsWithFailures { get; set; }

        /// <summary>On flows that didn't run while the table they watch had new or changed rows.</summary>
        public List<SilentFlowInfo> SilentFlows { get; private set; }

        /// <summary>How the silent-flow check ran, or why it didn't.</summary>
        public string SilentCheckNote { get; set; }
    }

    /// <summary>A flow with a Dataverse trigger, taken from the last audit, for the silent-flow check.</summary>
    public sealed class SilentFlowCandidate
    {
        public Guid WorkflowId { get; set; }
        public string TableName { get; set; }
        public int? Message { get; set; }
        public int? Scope { get; set; }
        public bool HasRowFilter { get; set; }

        /// <summary>Run history in Dataverse only covers solution flows.</summary>
        public bool InSolution { get; set; }

        public static SilentFlowCandidate From(FlowInventoryItem flow)
        {
            if (flow == null || flow.DataverseTrigger == null || string.IsNullOrEmpty(flow.DataverseTrigger.TableName))
            {
                return null;
            }

            return new SilentFlowCandidate
            {
                WorkflowId = flow.WorkflowId,
                TableName = flow.DataverseTrigger.TableName,
                Message = flow.DataverseTrigger.Message,
                Scope = flow.DataverseTrigger.Scope,
                HasRowFilter = !string.IsNullOrWhiteSpace(flow.DataverseTrigger.FilterExpression) || flow.TriggerConditions.Count > 0,
                InSolution = flow.Solutions.Count > 0
            };
        }
    }

    /// <summary>Result of counting rows in a table.</summary>
    public sealed class TableRowCount
    {
        public long Rows { get; set; }

        /// <summary>True when the count hit the aggregate limit; <see cref="Rows"/> is then a lower bound.</summary>
        public bool AtLeast { get; set; }
    }

    /// <summary>An On flow with no runs while the table it watches was busy.</summary>
    public sealed class SilentFlowInfo
    {
        public Guid WorkflowId { get; set; }
        public string TableName { get; set; }
        public DateTime SinceUtc { get; set; }
        public long Rows { get; set; }
        public bool AtLeast { get; set; }

        /// <summary>"new" or "new or changed".</summary>
        public string RowKind { get; set; }

        /// <summary>True when rows were counted without the flow's filter or scope, so some may not qualify.</summary>
        public bool Approximate { get; set; }

        public string Describe()
        {
            return string.Format(
                "No runs since {0:yyyy-MM-dd HH:mm} UTC, while {1}{2:N0} {3} row(s) appeared in table '{4}'{5}.",
                SinceUtc, AtLeast ? "at least " : string.Empty, Rows, RowKind, TableName,
                Approximate ? " (counted without the flow's row filter, scope or trigger conditions)" : string.Empty);
        }
    }
}
