using System;
using System.ComponentModel;
using FlowHealthRepairCenter.Core.Compare;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;

namespace FlowHealthRepairCenter.UI
{
    // Flat, display-only rows for the grids. [Browsable(false)] hides a property from auto-generated
    // columns. A hidden "<Column>Rank" property makes SortableBindingList sort that column by meaning.

    public sealed class FlowRow
    {
        [Browsable(false)] public Guid WorkflowId { get; set; }
        [Browsable(false)] public FlowInventoryItem Flow { get; set; }
        [Browsable(false)] public int HealthRank { get; set; }

        [DisplayName("Health")] public string Health { get; set; }
        [DisplayName("Flow")] public string Name { get; set; }
        [DisplayName("State")] public string State { get; set; }
        [DisplayName("Owner")] public string Owner { get; set; }
        [DisplayName("Solutions")] public string Solutions { get; set; }
        [DisplayName("Connectors")] public int Connectors { get; set; }
        [DisplayName("Findings")] public int Findings { get; set; }
        [DisplayName("Modified")] public DateTime? ModifiedOn { get; set; }
    }

    public sealed class FlowConnectorRow
    {
        [DisplayName("Connector")] public string Connector { get; set; }
        [DisplayName("Binding")] public string Binding { get; set; }
        [DisplayName("Connection reference")] public string Reference { get; set; }
        [DisplayName("Status")] public string Status { get; set; }
    }

    public sealed class ReferenceRow
    {
        [Browsable(false)] public ConnectionReferenceInfo Reference { get; set; }
        [Browsable(false)] public int HealthRank { get; set; }

        [DisplayName("Logical name")] public string LogicalName { get; set; }
        [DisplayName("Display name")] public string DisplayName { get; set; }
        [DisplayName("Connector")] public string Connector { get; set; }
        [DisplayName("Connection bound")] public string Bound { get; set; }
        [DisplayName("Active")] public string Active { get; set; }
        [DisplayName("Managed")] public string Managed { get; set; }
        [DisplayName("Used by flows")] public int UsedBy { get; set; }
        [DisplayName("Connection health")] public string Health { get; set; }
        [DisplayName("Health detail")] public string HealthDetail { get; set; }
    }

    public sealed class FindingRow
    {
        [Browsable(false)] public AuditFinding Finding { get; set; }
        [Browsable(false)] public int SeverityRank { get; set; }

        [DisplayName("Severity")] public string Severity { get; set; }
        [DisplayName("Status")] public string Status { get; set; }
        [DisplayName("Rule")] public string RuleId { get; set; }
        [DisplayName("Flow")] public string Flow { get; set; }
        [DisplayName("Connection reference")] public string Reference { get; set; }
        [DisplayName("Finding")] public string Title { get; set; }
        [DisplayName("Recommended action")] public string Action { get; set; }
    }

    public sealed class PlanRow
    {
        [Browsable(false)] public RepairItem Item { get; set; }
        [Browsable(false)] public int StatusRank { get; set; }

        [DisplayName("Status")] public string Status { get; set; }
        [DisplayName("Action")] public string Action { get; set; }
        [DisplayName("Target")] public string Target { get; set; }
        [DisplayName("From")] public string From { get; set; }
        [DisplayName("To")] public string To { get; set; }
        [DisplayName("Flows affected")] public int Impact { get; set; }
        [DisplayName("Message")] public string Message { get; set; }
    }

    public sealed class ExecutionRow
    {
        [Browsable(false)] public int StatusRank { get; set; }

        [DisplayName("Status")] public string Status { get; set; }
        [DisplayName("Action")] public string Action { get; set; }
        [DisplayName("Target")] public string Target { get; set; }
        [DisplayName("Before")] public string Before { get; set; }
        [DisplayName("Requested")] public string Requested { get; set; }
        [DisplayName("Observed after")] public string Observed { get; set; }
        [DisplayName("Message")] public string Message { get; set; }
        [DisplayName("Completed (UTC)")] public DateTime? CompletedUtc { get; set; }
    }

    public sealed class DifferenceRow
    {
        [Browsable(false)] public SnapshotDifference Difference { get; set; }
        [Browsable(false)] public int SeverityRank { get; set; }

        [DisplayName("Severity")] public string Severity { get; set; }
        [DisplayName("Type")] public string Category { get; set; }
        [DisplayName("Name")] public string Name { get; set; }
        [DisplayName("Difference")] public string Kind { get; set; }
        [DisplayName("Property")] public string Property { get; set; }
        [DisplayName("Baseline")] public string Baseline { get; set; }
        [DisplayName("Current")] public string Current { get; set; }
        [DisplayName("Note")] public string Note { get; set; }
    }

    public sealed class RunRow
    {
        [DisplayName("Status")] public string Status { get; set; }
        [DisplayName("Started")] public DateTime? Started { get; set; }
        [DisplayName("Duration (s)")] public double? DurationSeconds { get; set; }
        [DisplayName("Trigger")] public string Trigger { get; set; }
        [DisplayName("Error")] public string Error { get; set; }
        [DisplayName("Run id")] public string RunId { get; set; }
    }

    /// <summary>Row of the Bulk on/off grid. Only <see cref="Selected"/> is editable.</summary>
    public sealed class BulkRow
    {
        [Browsable(false)] public FlowInventoryItem Flow { get; set; }
        [Browsable(false)] public int HealthRank { get; set; }

        [DisplayName("Select")] public bool Selected { get; set; }
        [DisplayName("Flow")] public string Name { get; set; }
        [DisplayName("State")] public string State { get; set; }
        [DisplayName("Health")] public string Health { get; set; }
        [DisplayName("Managed")] public string Managed { get; set; }
        [DisplayName("Calls child flows")] public string ChildFlows { get; set; }
        [DisplayName("Called by")] public string CalledBy { get; set; }
        [DisplayName("Modified")] public DateTime? ModifiedOn { get; set; }
    }
}
