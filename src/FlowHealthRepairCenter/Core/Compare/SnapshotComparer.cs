using System;
using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Compare
{
    public enum DifferenceKind
    {
        OnlyInBaseline,
        OnlyInCurrent,
        Changed
    }

    /// <summary>One difference between a baseline snapshot (e.g. UAT) and the current audit (e.g. PROD).</summary>
    public sealed class SnapshotDifference
    {
        /// <summary>FHRC007: differs from the environment baseline.</summary>
        public const string RuleId = "FHRC007";

        public string Category { get; set; }
        public string Key { get; set; }
        public DifferenceKind Kind { get; set; }
        public string Property { get; set; }
        public string BaselineValue { get; set; }
        public string CurrentValue { get; set; }
        public Severity Severity { get; set; }
        public string Note { get; set; }
    }

    /// <summary>
    /// Compares two audit snapshots. Flows are matched by workflow id (solution import keeps it)
    /// and then by name; connection references by logical name. Connection ids are environment
    /// specific and are therefore never compared, only whether a connection is bound.
    /// </summary>
    public static class SnapshotComparer
    {
        public const string FlowCategory = "Flow";
        public const string ReferenceCategory = "Connection reference";

        public static IReadOnlyList<SnapshotDifference> Compare(AuditSnapshot baseline, AuditSnapshot current)
        {
            if (baseline == null) throw new ArgumentNullException("baseline");
            if (current == null) throw new ArgumentNullException("current");

            var differences = new List<SnapshotDifference>();
            CompareFlows(baseline, current, differences);
            CompareReferences(baseline, current, differences);

            return differences
                .OrderByDescending(d => d.Severity)
                .ThenBy(d => d.Category, StringComparer.Ordinal)
                .ThenBy(d => d.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void CompareFlows(AuditSnapshot baseline, AuditSnapshot current, List<SnapshotDifference> differences)
        {
            var unmatchedCurrent = current.Flows.ToList();
            var currentById = current.Flows.GroupBy(f => f.WorkflowId).ToDictionary(g => g.Key, g => g.First());

            foreach (var expected in baseline.Flows)
            {
                FlowInventoryItem actual;
                if (!currentById.TryGetValue(expected.WorkflowId, out actual) || !unmatchedCurrent.Contains(actual))
                {
                    actual = unmatchedCurrent.FirstOrDefault(f => string.Equals(f.Name, expected.Name, StringComparison.OrdinalIgnoreCase));
                }

                if (actual == null)
                {
                    differences.Add(new SnapshotDifference
                    {
                        Category = FlowCategory,
                        Key = expected.Name,
                        Kind = DifferenceKind.OnlyInBaseline,
                        BaselineValue = expected.State.ToString(),
                        Severity = Severity.Warning,
                        Note = "Flow is missing from the current environment."
                    });
                    continue;
                }

                unmatchedCurrent.Remove(actual);

                if (expected.State != actual.State)
                {
                    differences.Add(Changed(FlowCategory, expected.Name, "State", expected.State.ToString(), actual.State.ToString(),
                        actual.State == FlowState.On ? Severity.Info : Severity.Warning,
                        actual.State == FlowState.On ? null : "Flow is on in the baseline but not here."));
                }

                var expectedRefs = ReferenceNames(expected);
                var actualRefs = ReferenceNames(actual);
                if (!expectedRefs.SetEquals(actualRefs))
                {
                    differences.Add(Changed(FlowCategory, expected.Name, "Connection references",
                        string.Join(", ", expectedRefs.OrderBy(n => n)), string.Join(", ", actualRefs.OrderBy(n => n)),
                        Severity.High, "The flow uses different connection references than the baseline."));
                }

                var expectedEmbedded = expected.References.Count(r => r.Kind == ReferenceUsageKind.EmbeddedConnection);
                var actualEmbedded = actual.References.Count(r => r.Kind == ReferenceUsageKind.EmbeddedConnection);
                if (expectedEmbedded != actualEmbedded)
                {
                    differences.Add(Changed(FlowCategory, expected.Name, "Embedded connections",
                        expectedEmbedded.ToString(), actualEmbedded.ToString(), Severity.Warning, null));
                }

                if (expected.IsManaged != actual.IsManaged)
                {
                    differences.Add(Changed(FlowCategory, expected.Name, "Managed",
                        expected.IsManaged ? "Yes" : "No", actual.IsManaged ? "Yes" : "No", Severity.Info, null));
                }
            }

            foreach (var extra in unmatchedCurrent)
            {
                differences.Add(new SnapshotDifference
                {
                    Category = FlowCategory,
                    Key = extra.Name,
                    Kind = DifferenceKind.OnlyInCurrent,
                    CurrentValue = extra.State.ToString(),
                    Severity = Severity.Info,
                    Note = "Flow exists only in the current environment."
                });
            }
        }

        private static void CompareReferences(AuditSnapshot baseline, AuditSnapshot current, List<SnapshotDifference> differences)
        {
            var currentByName = current.ConnectionReferences
                .Where(r => !string.IsNullOrEmpty(r.LogicalName))
                .GroupBy(r => r.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var usedInCurrent = new HashSet<string>(current.Flows.SelectMany(ReferenceNames), StringComparer.OrdinalIgnoreCase);
            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var expected in baseline.ConnectionReferences.Where(r => !string.IsNullOrEmpty(r.LogicalName)))
            {
                ConnectionReferenceInfo actual;
                if (!currentByName.TryGetValue(expected.LogicalName, out actual))
                {
                    differences.Add(new SnapshotDifference
                    {
                        Category = ReferenceCategory,
                        Key = expected.LogicalName,
                        Kind = DifferenceKind.OnlyInBaseline,
                        BaselineValue = expected.ConnectorName,
                        Severity = usedInCurrent.Contains(expected.LogicalName) ? Severity.Critical : Severity.Warning,
                        Note = usedInCurrent.Contains(expected.LogicalName)
                            ? "Missing here but used by flows in this environment."
                            : "Missing from the current environment."
                    });
                    continue;
                }

                matched.Add(actual.LogicalName);

                if (!RepairSafeEquals(expected.ConnectorName, actual.ConnectorName))
                {
                    differences.Add(Changed(ReferenceCategory, expected.LogicalName, "Connector", expected.ConnectorName, actual.ConnectorName, Severity.High, null));
                }

                if (expected.IsBound && !actual.IsBound)
                {
                    differences.Add(Changed(ReferenceCategory, expected.LogicalName, "Connection bound", "Yes", "No",
                        usedInCurrent.Contains(actual.LogicalName) ? Severity.High : Severity.Warning,
                        "Bound in the baseline but has no connection here."));
                }
                else if (!expected.IsBound && actual.IsBound)
                {
                    differences.Add(Changed(ReferenceCategory, expected.LogicalName, "Connection bound", "No", "Yes", Severity.Info, null));
                }

                if (expected.IsActive != actual.IsActive)
                {
                    differences.Add(Changed(ReferenceCategory, expected.LogicalName, "Active",
                        expected.IsActive ? "Yes" : "No", actual.IsActive ? "Yes" : "No",
                        actual.IsActive ? Severity.Info : Severity.High, null));
                }
            }

            foreach (var extra in current.ConnectionReferences.Where(r => !string.IsNullOrEmpty(r.LogicalName) && !matched.Contains(r.LogicalName)))
            {
                differences.Add(new SnapshotDifference
                {
                    Category = ReferenceCategory,
                    Key = extra.LogicalName,
                    Kind = DifferenceKind.OnlyInCurrent,
                    CurrentValue = extra.ConnectorName,
                    Severity = Severity.Info,
                    Note = "Exists only in the current environment."
                });
            }
        }

        private static HashSet<string> ReferenceNames(FlowInventoryItem flow)
        {
            return new HashSet<string>(
                flow.References
                    .Where(r => r.Kind == ReferenceUsageKind.ConnectionReference && !string.IsNullOrEmpty(r.ConnectionReferenceLogicalName))
                    .Select(r => r.ConnectionReferenceLogicalName.ToLowerInvariant()),
                StringComparer.OrdinalIgnoreCase);
        }

        private static SnapshotDifference Changed(string category, string key, string property, string baseline, string current, Severity severity, string note)
        {
            return new SnapshotDifference
            {
                Category = category,
                Key = key,
                Kind = DifferenceKind.Changed,
                Property = property,
                BaselineValue = baseline,
                CurrentValue = current,
                Severity = severity,
                Note = note
            };
        }

        private static bool RepairSafeEquals(string a, string b)
        {
            return string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }
}
