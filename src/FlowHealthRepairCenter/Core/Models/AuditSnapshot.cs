using System;
using System.Collections.Generic;

namespace FlowHealthRepairCenter.Core.Models
{
    /// <summary>Immutable result of one audit run. Everything the UI and reports show comes from here.</summary>
    public sealed class AuditSnapshot
    {
        public AuditSnapshot(
            string environmentName,
            string environmentUrl,
            string scopeDescription,
            string toolVersion,
            IReadOnlyList<FlowInventoryItem> flows,
            IReadOnlyList<ConnectionReferenceInfo> connectionReferences,
            IReadOnlyList<AuditFinding> findings)
        {
            SnapshotId = Guid.NewGuid();
            CapturedOnUtc = DateTime.UtcNow;
            EnvironmentName = environmentName;
            EnvironmentUrl = environmentUrl;
            ScopeDescription = scopeDescription;
            ToolVersion = toolVersion;
            Flows = flows ?? new List<FlowInventoryItem>();
            ConnectionReferences = connectionReferences ?? new List<ConnectionReferenceInfo>();
            Findings = findings ?? new List<AuditFinding>();
        }

        public Guid SnapshotId { get; private set; }
        public DateTime CapturedOnUtc { get; private set; }
        public string EnvironmentName { get; private set; }
        public string EnvironmentUrl { get; private set; }
        public string ScopeDescription { get; private set; }
        public string ToolVersion { get; private set; }

        public IReadOnlyList<FlowInventoryItem> Flows { get; private set; }
        public IReadOnlyList<ConnectionReferenceInfo> ConnectionReferences { get; private set; }
        public IReadOnlyList<AuditFinding> Findings { get; private set; }
    }
}
