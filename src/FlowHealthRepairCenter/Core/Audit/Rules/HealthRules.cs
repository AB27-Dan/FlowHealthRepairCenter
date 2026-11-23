using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Audit.Rules
{
    /// <summary>
    /// FHRC004 — the connection bound to a reference the flow uses is confirmed unusable by the
    /// management API (error status, or deleted when checked with admin scope).
    /// </summary>
    public sealed class ConnectionUnusableRule : IAuditRule
    {
        public string RuleId { get { return "FHRC004"; } }
        public string Title { get { return "Connection is not usable"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            if (!context.ConnectionHealthChecked)
            {
                yield break;
            }

            foreach (var pair in Finding.ReferenceUsages(context))
            {
                var reference = context.FindReference(pair.Value.ConnectionReferenceLogicalName);
                if (reference == null || !reference.IsBound)
                {
                    continue;
                }

                if (reference.HealthState != ConnectionHealthState.Error && reference.HealthState != ConnectionHealthState.NotFound)
                {
                    continue;
                }

                var description = reference.HealthState == ConnectionHealthState.NotFound
                    ? string.Format("Connection reference '{0}' points at connection '{1}', which no longer exists in this environment.", reference.LogicalName, reference.ConnectionId)
                    : string.Format("The connection bound to '{0}' reports an error: {1}", reference.LogicalName, string.IsNullOrEmpty(reference.HealthDetail) ? "(no detail)" : reference.HealthDetail);

                var finding = Finding.For(
                    RuleId, Severity.Critical, FindingStatus.Confirmed, pair.Key, reference.LogicalName,
                    Title,
                    description,
                    "Fix the connection (re-authenticate it in Power Automate) or rebind the reference to a working connection with the Repair tab.");
                finding.Evidence["connectionId"] = reference.ConnectionId;
                finding.Evidence["healthState"] = reference.HealthState.ToString();
                yield return finding;
            }
        }
    }

    /// <summary>
    /// FHRC010 — the health check ran but this connection could not be seen (user scope, not shared
    /// with the signed-in user). Reported once per reference, as Unknown, never as healthy.
    /// </summary>
    public sealed class ConnectionNotVerifiableRule : IAuditRule
    {
        public string RuleId { get { return "FHRC010"; } }
        public string Title { get { return "Connection status could not be verified"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            if (!context.ConnectionHealthChecked)
            {
                yield break;
            }

            var used = new HashSet<string>(
                Finding.ReferenceUsages(context).Select(p => p.Value.ConnectionReferenceLogicalName),
                System.StringComparer.OrdinalIgnoreCase);

            foreach (var reference in context.ConnectionReferences)
            {
                if (!reference.IsBound
                    || reference.HealthState != ConnectionHealthState.NotVisible
                    || !used.Contains(reference.LogicalName ?? string.Empty))
                {
                    continue;
                }

                var finding = Finding.For(
                    RuleId, Severity.Unknown, FindingStatus.NotChecked, null, reference.LogicalName,
                    Title,
                    string.Format(
                        "Connection '{0}' used by '{1}' is not visible to the signed-in account, so its status is unknown.",
                        reference.ConnectionId, reference.LogicalName),
                    "Sign in with an account that can see the connection, or turn on admin scope in Settings (requires a Power Platform admin role).");
                finding.Evidence["connectionId"] = reference.ConnectionId;
                finding.Evidence["healthState"] = reference.HealthState.ToString();
                yield return finding;
            }
        }
    }
}
