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
    }
}
