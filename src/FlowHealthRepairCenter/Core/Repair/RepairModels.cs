using System;
using System.Collections.Generic;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Repair
{
    public enum RepairActionType
    {
        /// <summary>Change the connection bound to a connection reference (affects every flow using it).</summary>
        RebindConnectionReference,

        /// <summary>Turn a cloud flow on (statecode 1).</summary>
        TurnFlowOn,

        /// <summary>Turn a cloud flow off (statecode 0).</summary>
        TurnFlowOff
    }

    public enum CheckOutcome
    {
        Passed,
        Warning,
        Failed,
        NotChecked
    }

    public enum RepairItemStatus
    {
        /// <summary>Created, preflight not run yet.</summary>
        Planned,

        /// <summary>All required checks passed. Can be approved and executed.</summary>
        Ready,

        /// <summary>A required check could not be completed. Not executable.</summary>
        ManualInterventionRequired,

        /// <summary>A required check failed. Not executable.</summary>
        Blocked,

        Succeeded,
        Failed,

        /// <summary>The write may or may not have happened; verification could not confirm either way.</summary>
        Uncertain,

        /// <summary>Not executed (not approved, state changed after approval, or cancelled).</summary>
        Skipped
    }

    /// <summary>Where a proposed target connection came from.</summary>
    public enum ConnectionCandidateSource
    {
        /// <summary>Listed by the Power Apps connections API, with a status.</summary>
        ManagementApi,

        /// <summary>Already bound to another connection reference in this environment.</summary>
        OtherReference,

        /// <summary>The connection the reference had before a previous execution (rollback).</summary>
        PreviousValue
    }

    public sealed class ConnectionCandidate
    {
        public string ConnectionName { get; set; }
        public string ConnectorName { get; set; }
        public string DisplayName { get; set; }
        public ConnectionCandidateSource Source { get; set; }
        public ConnectionHealthState HealthState { get; set; }
        public string Detail { get; set; }

        public override string ToString()
        {
            return string.Format(
                "{0}  [{1}, {2}]{3}",
                string.IsNullOrEmpty(DisplayName) ? ConnectionName : DisplayName + " (" + ConnectionName + ")",
                HealthState,
                Source == ConnectionCandidateSource.ManagementApi ? "from API"
                    : Source == ConnectionCandidateSource.OtherReference ? "used by another reference"
                    : "previous connection",
                string.IsNullOrEmpty(Detail) ? string.Empty : " - " + Detail);
        }
    }

    public sealed class PreflightCheck
    {
        public PreflightCheck(string name, CheckOutcome outcome, string detail, bool required = true)
        {
            Name = name;
            Outcome = outcome;
            Detail = detail;
            Required = required;
        }

        public string Name { get; private set; }
        public CheckOutcome Outcome { get; private set; }
        public string Detail { get; private set; }

        /// <summary>A required check that is NotChecked makes the item "manual intervention required".</summary>
        public bool Required { get; private set; }
    }

    /// <summary>One proposed change. Before/After are compared with live data at execution time.</summary>
    public sealed class RepairItem
    {
        public RepairItem()
        {
            ItemId = Guid.NewGuid();
            Checks = new List<PreflightCheck>();
            ImpactedFlows = new List<string>();
            Status = RepairItemStatus.Planned;
        }

        public Guid ItemId { get; set; }
        public RepairActionType ActionType { get; set; }

        /// <summary>connectionreferenceid or workflowid.</summary>
        public Guid TargetId { get; set; }

        /// <summary>Logical name of the reference or name of the flow.</summary>
        public string TargetName { get; set; }

        /// <summary>Connection id (rebind) or flow state (On/Off) captured in the audit snapshot.</summary>
        public string BeforeValue { get; set; }

        /// <summary>Desired connection id or flow state.</summary>
        public string AfterValue { get; set; }

        public string ConnectorName { get; set; }

        /// <summary>For rebinding: the target connection and how it was found.</summary>
        public ConnectionCandidate TargetConnection { get; set; }

        public List<string> ImpactedFlows { get; private set; }
        public List<PreflightCheck> Checks { get; private set; }
        public RepairItemStatus Status { get; set; }
        public string Message { get; set; }

        public string Describe()
        {
            switch (ActionType)
            {
                case RepairActionType.RebindConnectionReference:
                    return string.Format("Rebind '{0}' from '{1}' to '{2}'", TargetName, string.IsNullOrEmpty(BeforeValue) ? "(none)" : BeforeValue, AfterValue);
                case RepairActionType.TurnFlowOn:
                    return string.Format("Turn on flow '{0}'", TargetName);
                default:
                    return string.Format("Turn off flow '{0}'", TargetName);
            }
        }
    }

    public sealed class RepairPlan
    {
        public RepairPlan()
        {
            PlanId = Guid.NewGuid();
            CreatedOnUtc = DateTime.UtcNow;
            Items = new List<RepairItem>();
        }

        public Guid PlanId { get; set; }
        public DateTime CreatedOnUtc { get; set; }
        public Guid SnapshotId { get; set; }
        public Guid OrganizationId { get; set; }
        public string EnvironmentName { get; set; }
        public string EnvironmentUrl { get; set; }

        /// <summary>
        /// When true, a target connection whose health could not be verified does not block the item.
        /// Off by default; recorded in the execution report when used.
        /// </summary>
        public bool AllowUnverifiedTargets { get; set; }

        public List<RepairItem> Items { get; private set; }
    }

    public sealed class RepairItemResult
    {
        public Guid ItemId { get; set; }
        public RepairActionType ActionType { get; set; }
        public Guid TargetId { get; set; }
        public string TargetName { get; set; }
        public string ConnectorName { get; set; }
        public string BeforeValue { get; set; }
        public string RequestedValue { get; set; }

        /// <summary>Value read back after the change (verification).</summary>
        public string ObservedValue { get; set; }

        public RepairItemStatus Status { get; set; }
        public string Message { get; set; }
        public DateTime? StartedUtc { get; set; }
        public DateTime? CompletedUtc { get; set; }
    }

    /// <summary>Audit trail of one execution. Exported as JSON/CSV; contains no secrets.</summary>
    public sealed class RepairExecutionResult
    {
        public RepairExecutionResult()
        {
            ExecutionId = Guid.NewGuid();
            Items = new List<RepairItemResult>();
        }

        public Guid ExecutionId { get; set; }
        public Guid PlanId { get; set; }
        public Guid SnapshotId { get; set; }
        public Guid OrganizationId { get; set; }
        public string EnvironmentName { get; set; }
        public string EnvironmentUrl { get; set; }
        public Guid ExecutedByUserId { get; set; }
        public string ExecutedBy { get; set; }
        public string ToolVersion { get; set; }
        public bool AllowUnverifiedTargets { get; set; }
        public DateTime StartedUtc { get; set; }
        public DateTime? CompletedUtc { get; set; }
        public List<RepairItemResult> Items { get; private set; }
    }

    /// <summary>Live state read from Dataverse by the gateway.</summary>
    public sealed class LiveConnectionReference
    {
        public Guid Id { get; set; }
        public string LogicalName { get; set; }
        public string ConnectorId { get; set; }
        public string ConnectionId { get; set; }
        public bool IsActive { get; set; }
    }

    public sealed class LiveFlow
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public FlowState State { get; set; }
    }
}
