using System;
using System.Collections.Generic;

namespace FlowHealthRepairCenter.Core.Models
{
    /// <summary>One diagnosed problem, always backed by evidence.</summary>
    public sealed class AuditFinding
    {
        public AuditFinding()
        {
            Evidence = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Stable id built from rule, flow and reference, so the same problem has the same id
        /// across audits (useful for comparing snapshots and for repair plans later).
        /// </summary>
        public string FindingId
        {
            get
            {
                var subject = !string.IsNullOrEmpty(SubjectKey) ? SubjectKey : ConnectionReferenceLogicalName;
                return string.Format(
                    "{0}|{1}|{2}",
                    RuleId,
                    WorkflowId.HasValue ? WorkflowId.Value.ToString("D") : "-",
                    string.IsNullOrEmpty(subject) ? "-" : subject.ToLowerInvariant());
            }
        }

        /// <summary>
        /// Optional extra key that makes the finding unique within a flow when there is no
        /// connection reference (e.g. the definition key of an embedded connection).
        /// </summary>
        public string SubjectKey { get; set; }

        public string RuleId { get; set; }
        public Severity Severity { get; set; }
        public FindingStatus Status { get; set; }

        public Guid? WorkflowId { get; set; }
        public string FlowName { get; set; }
        public string ConnectionReferenceLogicalName { get; set; }

        public string Title { get; set; }
        public string Description { get; set; }
        public string RecommendedAction { get; set; }

        /// <summary>Facts that prove the finding. Never put tokens, secrets or callback URLs here.</summary>
        public Dictionary<string, string> Evidence { get; private set; }

        /// <summary>Always false in v0.1. Repair eligibility is decided by the future preflight engine.</summary>
        public bool AutoRepairEligible { get; set; }
    }
}
