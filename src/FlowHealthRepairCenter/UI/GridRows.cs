using System;
using System.ComponentModel;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.UI
{
    // Flat, display-only rows for the grids. [Browsable(false)] hides a property from auto-generated columns.

    public sealed class FlowRow
    {
        [Browsable(false)] public Guid WorkflowId { get; set; }
        [Browsable(false)] public FlowInventoryItem Flow { get; set; }

        /// <summary>Used for sorting the Health column by seriousness instead of alphabetically.</summary>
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
        [DisplayName("Logical name")] public string LogicalName { get; set; }
        [DisplayName("Display name")] public string DisplayName { get; set; }
        [DisplayName("Connector")] public string Connector { get; set; }
        [DisplayName("Connection bound")] public string Bound { get; set; }
        [DisplayName("Active")] public string Active { get; set; }
        [DisplayName("Managed")] public string Managed { get; set; }
        [DisplayName("Used by flows")] public int UsedBy { get; set; }
        [DisplayName("Connection health")] public string Health { get; set; }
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
}
