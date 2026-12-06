using System;
using System.Collections.Generic;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Audit
{
    /// <summary>In-memory data a rule can inspect. Rules never call Dataverse themselves.</summary>
    public sealed class AuditContext
    {
        private readonly Dictionary<string, ConnectionReferenceInfo> _referencesByLogicalName;

        public AuditContext(
            IReadOnlyList<FlowInventoryItem> flows,
            IReadOnlyList<ConnectionReferenceInfo> connectionReferences,
            bool isFullEnvironmentScope,
            bool connectionHealthChecked = false)
        {
            ConnectionHealthChecked = connectionHealthChecked;
            Flows = flows ?? new List<FlowInventoryItem>();
            ConnectionReferences = connectionReferences ?? new List<ConnectionReferenceInfo>();
            IsFullEnvironmentScope = isFullEnvironmentScope;

            _referencesByLogicalName = new Dictionary<string, ConnectionReferenceInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var reference in ConnectionReferences)
            {
                if (!string.IsNullOrWhiteSpace(reference.LogicalName) && !_referencesByLogicalName.ContainsKey(reference.LogicalName))
                {
                    _referencesByLogicalName.Add(reference.LogicalName, reference);
                }
            }
        }

        public IReadOnlyList<FlowInventoryItem> Flows { get; private set; }
        public IReadOnlyList<ConnectionReferenceInfo> ConnectionReferences { get; private set; }

        /// <summary>
        /// True when every cloud flow in the environment was audited (no solution filter).
        /// Rules such as "unused reference" are only meaningful in that case.
        /// </summary>
        public bool IsFullEnvironmentScope { get; private set; }

        /// <summary>True when <see cref="ConnectionReferenceInfo.HealthState"/> values come from a real check.</summary>
        public bool ConnectionHealthChecked { get; private set; }

        /// <summary>True when <see cref="TriggerRegistrations"/> was read from Dataverse.</summary>
        public bool TriggerRegistrationsChecked { get; set; }

        private IReadOnlyList<TriggerRegistrationInfo> _triggerRegistrations = new List<TriggerRegistrationInfo>();

        /// <summary>Active Dataverse trigger registrations (callbackregistration rows) of the environment.</summary>
        public IReadOnlyList<TriggerRegistrationInfo> TriggerRegistrations
        {
            get { return _triggerRegistrations; }
            set { _triggerRegistrations = value ?? new List<TriggerRegistrationInfo>(); }
        }

        /// <summary>Registrations whose name links them to this flow.</summary>
        public IReadOnlyList<TriggerRegistrationInfo> RegistrationsFor(Guid workflowId)
        {
            return System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(_triggerRegistrations, r => r.WorkflowId == workflowId));
        }

        /// <summary>Registrations on a table whose name (older format) doesn't identify a flow.</summary>
        public IReadOnlyList<TriggerRegistrationInfo> UnlinkedRegistrationsOn(string table)
        {
            return System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(
                _triggerRegistrations,
                r => !r.WorkflowId.HasValue && string.Equals(r.EntityName, table, StringComparison.OrdinalIgnoreCase)));
        }

        public ConnectionReferenceInfo FindReference(string logicalName)
        {
            if (string.IsNullOrWhiteSpace(logicalName))
            {
                return null;
            }

            ConnectionReferenceInfo reference;
            return _referencesByLogicalName.TryGetValue(logicalName.Trim(), out reference) ? reference : null;
        }
    }
}
