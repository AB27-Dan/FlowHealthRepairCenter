using System;
using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Audit.Rules
{
    internal static class Finding
    {
        public static AuditFinding For(
            string ruleId,
            Severity severity,
            FindingStatus status,
            FlowInventoryItem flow,
            string referenceLogicalName,
            string title,
            string description,
            string recommendedAction)
        {
            return new AuditFinding
            {
                RuleId = ruleId,
                Severity = severity,
                Status = status,
                WorkflowId = flow != null ? flow.WorkflowId : (Guid?)null,
                FlowName = flow != null ? flow.Name : null,
                ConnectionReferenceLogicalName = referenceLogicalName,
                Title = title,
                Description = description,
                RecommendedAction = recommendedAction,
                AutoRepairEligible = false
            };
        }

        public static IEnumerable<KeyValuePair<FlowInventoryItem, FlowReferenceUsage>> ReferenceUsages(AuditContext context)
        {
            foreach (var flow in context.Flows)
            {
                foreach (var usage in flow.References.Where(u => u.Kind == ReferenceUsageKind.ConnectionReference))
                {
                    yield return new KeyValuePair<FlowInventoryItem, FlowReferenceUsage>(flow, usage);
                }
            }
        }
    }

    /// <summary>FHRC001 — the definition points at a connection reference that does not exist in Dataverse.</summary>
    public sealed class MissingConnectionReferenceRule : IAuditRule
    {
        public string RuleId { get { return "FHRC001"; } }
        public string Title { get { return "Missing connection reference"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var pair in Finding.ReferenceUsages(context))
            {
                var usage = pair.Value;
                if (context.FindReference(usage.ConnectionReferenceLogicalName) != null)
                {
                    continue;
                }

                var finding = Finding.For(
                    RuleId, Severity.Critical, FindingStatus.Confirmed, pair.Key, usage.ConnectionReferenceLogicalName,
                    Title,
                    string.Format(
                        "The flow definition uses connection reference '{0}' for connector '{1}', but no connectionreference row with that logical name exists in this environment.",
                        usage.ConnectionReferenceLogicalName, usage.ApiName),
                    "Import or create the connection reference (usually by importing the solution that contains it), or update the flow to use an existing reference.");
                finding.Evidence["definitionKey"] = usage.DefinitionKey;
                finding.Evidence["definitionReferenceFound"] = "true";
                finding.Evidence["referenceRecordFound"] = "false";
                finding.Evidence["apiName"] = usage.ApiName;
                yield return finding;
            }
        }
    }

    /// <summary>FHRC002 — the reference exists but has no connection bound to it.</summary>
    public sealed class UnboundConnectionReferenceRule : IAuditRule
    {
        public string RuleId { get { return "FHRC002"; } }
        public string Title { get { return "Connection reference has no connection"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var pair in Finding.ReferenceUsages(context))
            {
                var reference = context.FindReference(pair.Value.ConnectionReferenceLogicalName);
                if (reference == null || reference.IsBound)
                {
                    continue;
                }

                var finding = Finding.For(
                    RuleId, Severity.High, FindingStatus.Confirmed, pair.Key, reference.LogicalName,
                    Title,
                    string.Format("Connection reference '{0}' exists but no connection is assigned to it. The flow cannot run until it is bound.", reference.LogicalName),
                    "Assign a valid connection to the reference (Solutions > Connection references, or a deployment settings file).");
                finding.Evidence["referenceRecordFound"] = "true";
                finding.Evidence["connectionId"] = "(empty)";
                finding.Evidence["connectorId"] = reference.ConnectorId;
                yield return finding;
            }
        }
    }

    /// <summary>FHRC003 — the connector of the reference differs from the connector the flow expects.</summary>
    public sealed class ConnectorMismatchRule : IAuditRule
    {
        public string RuleId { get { return "FHRC003"; } }
        public string Title { get { return "Connector mismatch"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var pair in Finding.ReferenceUsages(context))
            {
                var usage = pair.Value;
                var reference = context.FindReference(usage.ConnectionReferenceLogicalName);
                if (reference == null)
                {
                    continue;
                }

                var referenceConnector = reference.ConnectorName;
                if (string.IsNullOrWhiteSpace(referenceConnector) || string.IsNullOrWhiteSpace(usage.ApiName))
                {
                    continue;
                }

                if (string.Equals(referenceConnector, usage.ApiName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var finding = Finding.For(
                    RuleId, Severity.High, FindingStatus.Confirmed, pair.Key, reference.LogicalName,
                    Title,
                    string.Format(
                        "The flow expects connector '{0}' but connection reference '{1}' is for connector '{2}'.",
                        usage.ApiName, reference.LogicalName, referenceConnector),
                    "Point the flow at a connection reference for the correct connector. Do not rebind this reference: other flows may depend on it.");
                finding.Evidence["flowApiName"] = usage.ApiName;
                finding.Evidence["referenceConnectorId"] = reference.ConnectorId;
                yield return finding;
            }
        }
    }

    /// <summary>FHRC008 — a connection reference that no audited cloud flow uses.</summary>
    public sealed class UnusedConnectionReferenceRule : IAuditRule
    {
        public string RuleId { get { return "FHRC008"; } }
        public string Title { get { return "Connection reference not used by any cloud flow"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            // With a solution filter, most references are "unused" by the filtered flows: that would be noise.
            if (!context.IsFullEnvironmentScope)
            {
                yield break;
            }

            // If any definition could not be parsed we cannot prove a reference is unused.
            var allParsed = context.Flows.All(f => f.DefinitionLoaded && string.IsNullOrEmpty(f.DefinitionError));

            var used = new HashSet<string>(
                Finding.ReferenceUsages(context).Select(p => p.Value.ConnectionReferenceLogicalName),
                StringComparer.OrdinalIgnoreCase);

            foreach (var reference in context.ConnectionReferences)
            {
                if (string.IsNullOrWhiteSpace(reference.LogicalName) || used.Contains(reference.LogicalName))
                {
                    continue;
                }

                var finding = Finding.For(
                    RuleId, Severity.Info, allParsed ? FindingStatus.Confirmed : FindingStatus.Unverified, null, reference.LogicalName,
                    Title,
                    string.Format(
                        "No audited cloud flow uses connection reference '{0}'. It may still be used by canvas apps or by flows the tool could not read.",
                        reference.LogicalName),
                    "Check canvas apps and solution dependencies before removing it.");
                finding.Evidence["connectorId"] = reference.ConnectorId;
                finding.Evidence["allDefinitionsParsed"] = allParsed ? "true" : "false";
                yield return finding;
            }
        }
    }

    /// <summary>FHRC014 — a flow uses a connection reference that is inactive (statecode = 1).</summary>
    public sealed class InactiveConnectionReferenceRule : IAuditRule
    {
        public string RuleId { get { return "FHRC014"; } }
        public string Title { get { return "Connection reference is inactive"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var pair in Finding.ReferenceUsages(context))
            {
                var reference = context.FindReference(pair.Value.ConnectionReferenceLogicalName);
                if (reference == null || reference.IsActive)
                {
                    continue;
                }

                var finding = Finding.For(
                    RuleId, Severity.High, FindingStatus.Confirmed, pair.Key, reference.LogicalName,
                    Title,
                    string.Format("Connection reference '{0}' is inactive.", reference.LogicalName),
                    "Activate the connection reference or switch the flow to an active one.");
                finding.Evidence["referenceStateCode"] = "1";
                yield return finding;
            }
        }
    }
}
