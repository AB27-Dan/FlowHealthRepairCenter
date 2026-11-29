using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Audit.Rules
{
    /// <summary>
    /// FHRC005 — flow is off or suspended. "Off" is informational: a disabled flow is not necessarily
    /// unhealthy. "Suspended" is a warning because the platform usually suspends flows for a reason
    /// (DLP policy, repeated failures, licensing).
    /// </summary>
    public sealed class FlowStateRule : IAuditRule
    {
        public string RuleId { get { return "FHRC005"; } }
        public string Title { get { return "Flow is not running"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var flow in context.Flows)
            {
                if (flow.State == FlowState.Off)
                {
                    var finding = Finding.For(
                        RuleId, Severity.Info, FindingStatus.Confirmed, flow, null,
                        "Flow is turned off",
                        "The flow is turned off (statecode = 0). This can be intentional.",
                        "Confirm that the flow is meant to be off in this environment.");
                    finding.Evidence["statecode"] = "0";
                    yield return finding;
                }
                else if (flow.State == FlowState.Suspended)
                {
                    var finding = Finding.For(
                        RuleId, Severity.Warning, FindingStatus.Confirmed, flow, null,
                        "Flow is suspended",
                        "The flow is suspended (statecode = 2). Power Automate suspends flows, for example, after a policy (DLP) violation or repeated failures.",
                        "Check the flow in Power Automate for the suspension reason before turning it back on.");
                    finding.Evidence["statecode"] = "2";
                    yield return finding;
                }
            }
        }
    }

    /// <summary>FHRC006 — the owning user is disabled.</summary>
    public sealed class OwnerRule : IAuditRule
    {
        public string RuleId { get { return "FHRC006"; } }
        public string Title { get { return "Flow owner is disabled"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var flow in context.Flows.Where(f => f.OwnerIsDisabled == true))
            {
                var finding = Finding.For(
                    RuleId, Severity.Warning, FindingStatus.Confirmed, flow, null,
                    Title,
                    string.Format("The flow is owned by '{0}', whose user account is disabled.", flow.OwnerName),
                    "Assign an active owner (preferably a service account or application user) and check that connections still work.");
                finding.Evidence["ownerType"] = flow.OwnerType;
                finding.Evidence["ownerIsDisabled"] = "true";
                yield return finding;
            }
        }
    }

    /// <summary>FHRC009 — the definition could not be read, so connector checks were skipped for this flow.</summary>
    public sealed class DefinitionParseRule : IAuditRule
    {
        public string RuleId { get { return "FHRC009"; } }
        public string Title { get { return "Flow definition could not be analysed"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var flow in context.Flows)
            {
                if (flow.DefinitionLoaded && string.IsNullOrEmpty(flow.DefinitionError))
                {
                    continue;
                }

                var finding = Finding.For(
                    RuleId, Severity.Warning, FindingStatus.NotChecked, flow, null,
                    Title,
                    string.IsNullOrEmpty(flow.DefinitionError) ? "The flow definition was not loaded." : flow.DefinitionError,
                    "Open the flow in Power Automate to check that it is valid. Connector checks were skipped for this flow.");
                finding.Evidence["definitionLoaded"] = flow.DefinitionLoaded ? "true" : "false";
                yield return finding;
            }
        }
    }

    /// <summary>
    /// FHRC013 — the flow embeds a connection instead of using a connection reference.
    /// Such flows cannot be re-bound per environment during solution deployment.
    /// </summary>
    public sealed class EmbeddedConnectionRule : IAuditRule
    {
        public string RuleId { get { return "FHRC013"; } }
        public string Title { get { return "Embedded connection instead of connection reference"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var flow in context.Flows)
            {
                foreach (var usage in flow.References.Where(u => u.Kind == ReferenceUsageKind.EmbeddedConnection))
                {
                    var finding = Finding.For(
                        RuleId, Severity.Warning, FindingStatus.Confirmed, flow, null,
                        Title,
                        string.Format(
                            "Connector '{0}' is bound to an embedded connection rather than a connection reference. It will not be re-bound automatically when the solution is deployed to another environment.",
                            usage.ApiName),
                        "Edit the flow in a solution and switch the connector to a connection reference.");
                    finding.SubjectKey = usage.DefinitionKey;
                    finding.Evidence["definitionKey"] = usage.DefinitionKey;
                    finding.Evidence["apiName"] = usage.ApiName;
                    yield return finding;
                }
            }
        }
    }

    /// <summary>FHRC015 — a connector entry whose binding the parser does not recognise.</summary>
    public sealed class UnclassifiedConnectorEntryRule : IAuditRule
    {
        public string RuleId { get { return "FHRC015"; } }
        public string Title { get { return "Unrecognised connector binding"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var flow in context.Flows)
            {
                foreach (var usage in flow.References.Where(u => u.Kind == ReferenceUsageKind.Unknown))
                {
                    var finding = Finding.For(
                        RuleId, Severity.Unknown, FindingStatus.NotChecked, flow, null,
                        Title,
                        string.Format(
                            "Connector entry '{0}' has neither a connection reference nor an embedded connection the tool recognises.",
                            usage.DefinitionKey),
                        "Inspect the flow manually. If this is a valid format, please report it so the parser can support it.");
                    finding.SubjectKey = usage.DefinitionKey;
                    finding.Evidence["definitionKey"] = usage.DefinitionKey;
                    finding.Evidence["apiName"] = usage.ApiName;
                    yield return finding;
                }
            }
        }
    }
}
