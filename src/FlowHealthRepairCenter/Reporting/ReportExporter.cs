using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FlowHealthRepairCenter.Core.Compare;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace FlowHealthRepairCenter.Reporting
{
    /// <summary>
    /// Writes audit, comparison and repair reports. Reports never contain flow definitions or
    /// tokens, so callback URLs and other secrets that can live in clientdata are never exported.
    /// </summary>
    public static class ReportExporter
    {
        public static void WriteFindingsCsv(AuditSnapshot snapshot, string path)
        {
            var header = new[]
            {
                "Severity", "Status", "RuleId", "Title", "Flow", "WorkflowId", "ConnectionReference",
                "Description", "RecommendedAction", "Evidence", "FindingId"
            };

            var rows = snapshot.Findings.Select(f => new[]
            {
                f.Severity.ToString(),
                f.Status.ToString(),
                f.RuleId,
                f.Title,
                f.FlowName,
                f.WorkflowId.HasValue ? f.WorkflowId.Value.ToString("D") : string.Empty,
                f.ConnectionReferenceLogicalName,
                f.Description,
                f.RecommendedAction,
                string.Join("; ", f.Evidence.Select(kv => kv.Key + "=" + kv.Value)),
                f.FindingId
            });

            WriteCsv(path, snapshot, header, rows);
        }

        public static void WriteInventoryCsv(AuditSnapshot snapshot, string path)
        {
            var worstByFlow = snapshot.Findings
                .Where(f => f.WorkflowId.HasValue)
                .GroupBy(f => f.WorkflowId.Value)
                .ToDictionary(g => g.Key, g => g.Max(f => f.Severity));

            var header = new[]
            {
                "Flow", "WorkflowId", "State", "Owner", "OwnerType", "OwnerDisabled", "Managed",
                "Solutions", "Connectors", "ConnectionReferences", "WorstSeverity", "ModifiedOnUtc"
            };

            var rows = snapshot.Flows.Select(f =>
            {
                Severity worst;
                var hasWorst = worstByFlow.TryGetValue(f.WorkflowId, out worst);
                return new[]
                {
                    f.Name,
                    f.WorkflowId.ToString("D"),
                    f.State.ToString(),
                    f.OwnerName,
                    f.OwnerType,
                    f.OwnerIsDisabled.HasValue ? (f.OwnerIsDisabled.Value ? "Yes" : "No") : string.Empty,
                    f.IsManaged ? "Yes" : "No",
                    string.Join(" | ", f.Solutions),
                    string.Join(" | ", f.References.Select(r => r.ApiName).Where(n => !string.IsNullOrEmpty(n)).Distinct()),
                    string.Join(" | ", f.References.Select(r => r.ConnectionReferenceLogicalName).Where(n => !string.IsNullOrEmpty(n)).Distinct()),
                    hasWorst ? worst.ToString() : "None",
                    f.ModifiedOn.HasValue ? f.ModifiedOn.Value.ToUniversalTime().ToString("u", CultureInfo.InvariantCulture) : string.Empty
                };
            });

            WriteCsv(path, snapshot, header, rows);
        }

        /// <summary>Machine-readable snapshot (flows, references, findings) without definitions.</summary>
        public static void WriteSnapshotJson(AuditSnapshot snapshot, string path)
        {
            WriteJson(snapshot, path);
        }

        /// <summary>Reads a snapshot written by <see cref="WriteSnapshotJson"/> (used as a comparison baseline).</summary>
        public static AuditSnapshot ReadSnapshotJson(string path)
        {
            var snapshot = JsonConvert.DeserializeObject<AuditSnapshot>(File.ReadAllText(path), JsonSettings());
            if (snapshot == null || snapshot.SnapshotId == Guid.Empty)
            {
                throw new InvalidDataException("The file is not a Flow Health & Repair Center audit snapshot.");
            }

            return snapshot;
        }

        public static void WritePlanJson(RepairPlan plan, string path)
        {
            WriteJson(plan, path);
        }

        public static void WriteExecutionJson(RepairExecutionResult execution, string path)
        {
            WriteJson(execution, path);
        }

        public static void WriteExecutionCsv(RepairExecutionResult execution, string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine(Line(new[] { "# Flow Health & Repair Center execution report", "v" + execution.ToolVersion }));
            sb.AppendLine(Line(new[] { "# Execution", execution.ExecutionId.ToString("D"), "Plan " + execution.PlanId.ToString("D"), "Snapshot " + execution.SnapshotId.ToString("D") }));
            sb.AppendLine(Line(new[] { "# Environment", execution.EnvironmentName, execution.EnvironmentUrl, execution.OrganizationId.ToString("D") }));
            sb.AppendLine(Line(new[] { "# Executed by", execution.ExecutedBy, execution.ExecutedByUserId.ToString("D") }));
            sb.AppendLine(Line(new[]
            {
                "# Started (UTC)", execution.StartedUtc.ToString("u", CultureInfo.InvariantCulture),
                "Completed (UTC)", execution.CompletedUtc.HasValue ? execution.CompletedUtc.Value.ToString("u", CultureInfo.InvariantCulture) : string.Empty,
                "Unverified targets allowed", execution.AllowUnverifiedTargets ? "Yes" : "No"
            }));
            sb.AppendLine(Line(new[] { "Status", "Action", "Target", "TargetId", "Connector", "Before", "Requested", "Observed", "Message", "StartedUtc", "CompletedUtc", "ItemId" }));

            foreach (var item in execution.Items)
            {
                sb.AppendLine(Line(new[]
                {
                    item.Status.ToString(),
                    item.ActionType.ToString(),
                    item.TargetName,
                    item.TargetId.ToString("D"),
                    item.ConnectorName,
                    item.BeforeValue,
                    item.RequestedValue,
                    item.ObservedValue,
                    item.Message,
                    item.StartedUtc.HasValue ? item.StartedUtc.Value.ToString("u", CultureInfo.InvariantCulture) : string.Empty,
                    item.CompletedUtc.HasValue ? item.CompletedUtc.Value.ToString("u", CultureInfo.InvariantCulture) : string.Empty,
                    item.ItemId.ToString("D")
                }));
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        public static void WriteDifferencesCsv(IEnumerable<SnapshotDifference> differences, AuditSnapshot baseline, AuditSnapshot current, string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine(Line(new[] { "# Baseline", baseline.EnvironmentName, baseline.ScopeDescription, baseline.CapturedOnUtc.ToString("u", CultureInfo.InvariantCulture) }));
            sb.AppendLine(Line(new[] { "# Current", current.EnvironmentName, current.ScopeDescription, current.CapturedOnUtc.ToString("u", CultureInfo.InvariantCulture) }));
            sb.AppendLine(Line(new[] { "Severity", "Category", "Name", "Difference", "Property", "Baseline", "Current", "Note" }));
            foreach (var d in differences)
            {
                sb.AppendLine(Line(new[] { d.Severity.ToString(), d.Category, d.Key, d.Kind.ToString(), d.Property, d.BaselineValue, d.CurrentValue, d.Note }));
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        internal static JsonSerializerSettings JsonSettings()
        {
            var settings = new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,
                NullValueHandling = NullValueHandling.Ignore,
                DateTimeZoneHandling = DateTimeZoneHandling.Utc,
                MissingMemberHandling = MissingMemberHandling.Ignore
            };
            settings.Converters.Add(new StringEnumConverter());
            return settings;
        }

        private static void WriteJson(object value, string path)
        {
            File.WriteAllText(path, JsonConvert.SerializeObject(value, JsonSettings()), new UTF8Encoding(false));
        }

        private static void WriteCsv(string path, AuditSnapshot snapshot, IEnumerable<string> header, IEnumerable<string[]> rows)
        {
            var sb = new StringBuilder();

            // Context lines so a report found later can be traced back to its environment and run.
            sb.AppendLine(Line(new[] { "# Flow Health & Repair Center", "v" + snapshot.ToolVersion }));
            sb.AppendLine(Line(new[] { "# Environment", snapshot.EnvironmentName, snapshot.EnvironmentUrl }));
            sb.AppendLine(Line(new[] { "# Scope", snapshot.ScopeDescription }));
            sb.AppendLine(Line(new[] { "# Captured (UTC)", snapshot.CapturedOnUtc.ToString("u", CultureInfo.InvariantCulture), "Snapshot " + snapshot.SnapshotId.ToString("D") }));
            sb.AppendLine(Line(header));

            foreach (var row in rows)
            {
                sb.AppendLine(Line(row));
            }

            // UTF-8 with BOM so Excel opens non-ASCII flow names correctly.
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        private static string Line(IEnumerable<string> values)
        {
            return string.Join(",", values.Select(Escape));
        }

        /// <summary>
        /// RFC 4180 quoting plus protection against spreadsheet formula injection:
        /// flow names are user-controlled and could start with =, +, - or @.
        /// </summary>
        internal static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            if ("=+-@\t\r".IndexOf(value[0]) >= 0)
            {
                value = "'" + value;
            }

            var mustQuote = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
            value = value.Replace("\"", "\"\"");
            return mustQuote ? "\"" + value + "\"" : value;
        }
    }
}
