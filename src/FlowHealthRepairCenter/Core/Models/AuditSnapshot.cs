using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace FlowHealthRepairCenter.Core.Models
{
    /// <summary>
    /// Result of one audit run. Everything the UI, reports, repair plans and comparisons use comes
    /// from here. Treated as immutable once the audit has finished.
    /// </summary>
    public sealed class AuditSnapshot
    {
        [JsonConstructor]
        private AuditSnapshot()
        {
            Flows = new List<FlowInventoryItem>();
            ConnectionReferences = new List<ConnectionReferenceInfo>();
            Findings = new List<AuditFinding>();
            TriggerRegistrations = new List<TriggerRegistrationInfo>();
        }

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
            TriggerRegistrations = new List<TriggerRegistrationInfo>();
        }

        [JsonProperty] public Guid SnapshotId { get; private set; }
        [JsonProperty] public DateTime CapturedOnUtc { get; private set; }
        [JsonProperty] public string EnvironmentName { get; private set; }
        [JsonProperty] public string EnvironmentUrl { get; private set; }
        [JsonProperty] public string ScopeDescription { get; private set; }
        [JsonProperty] public string ToolVersion { get; private set; }

        /// <summary>Dataverse organization id. Repair plans are only valid for this organization.</summary>
        public Guid OrganizationId { get; set; }

        /// <summary>Power Platform environment id (used by the management APIs). May be empty.</summary>
        public string EnvironmentId { get; set; }

        /// <summary>Unique name of the audited solution, or null for every cloud flow.</summary>
        public string SolutionUniqueName { get; set; }

        /// <summary>True when connection health was checked through the management API.</summary>
        public bool ConnectionHealthChecked { get; set; }

        /// <summary>How the health check ran, or why it did not.</summary>
        public string ConnectionHealthNote { get; set; }

        /// <summary>True when Dataverse trigger registrations (callbackregistration) were read.</summary>
        public bool TriggerRegistrationsChecked { get; set; }

        /// <summary>How the trigger registration check ran, or why it did not.</summary>
        public string TriggerRegistrationsNote { get; set; }

        /// <summary>Active trigger registrations of the environment, with their owners (never the callback URL).</summary>
        public List<TriggerRegistrationInfo> TriggerRegistrations { get; set; }

        [JsonProperty] public IReadOnlyList<FlowInventoryItem> Flows { get; private set; }
        [JsonProperty] public IReadOnlyList<ConnectionReferenceInfo> ConnectionReferences { get; private set; }
        [JsonProperty] public IReadOnlyList<AuditFinding> Findings { get; private set; }
    }
}
