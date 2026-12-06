using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Parsing;

namespace FlowHealthRepairCenter.Core.Audit.Rules
{
    // Rules for flows that are On but silently never run (FLOW-ISSUES section 6).
    // A Dataverse trigger works through a hidden trigger registration (callbackregistration row)
    // that belongs to the user who turned the flow on, not necessarily the flow owner.

    internal static class TriggerText
    {
        public const string FixSteps =
            "Turn the flow off. Delete its trigger registration (callbackregistration) if it is still there. " +
            "Turn the flow on while signed in as an active, licensed account (ideally a service account). " +
            "Then check that exactly one registration exists, owned by that account, and test with a new row.";

        public static void AddEvidence(AuditFinding finding, TriggerRegistrationInfo registration)
        {
            finding.Evidence["registrationId"] = registration.Id.ToString("D");
            finding.Evidence["table"] = registration.EntityName;
            finding.Evidence["registrationOwner"] = registration.OwnerName;
            finding.Evidence["ownerState"] = registration.OwnerState;
            if (registration.ModifiedOn.HasValue)
            {
                finding.Evidence["registeredOn"] = registration.ModifiedOn.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }

        public static IEnumerable<FlowInventoryItem> OnFlowsWithDataverseTrigger(AuditContext context)
        {
            return context.Flows.Where(f => f.State == FlowState.On && f.DataverseTrigger != null && !string.IsNullOrEmpty(f.DataverseTrigger.TableName));
        }
    }

    /// <summary>
    /// FHRC016 - the flow is On and has a Dataverse trigger, but no trigger registration exists for it,
    /// so Dataverse never starts it. When unlinked (older-format) registrations exist on the same table,
    /// one of them may belong to the flow, so the finding is only "unverified".
    /// </summary>
    public sealed class MissingTriggerRegistrationRule : IAuditRule
    {
        public string RuleId { get { return "FHRC016"; } }
        public string Title { get { return "Trigger is not registered"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            if (!context.TriggerRegistrationsChecked)
            {
                yield break;
            }

            foreach (var flow in TriggerText.OnFlowsWithDataverseTrigger(context))
            {
                if (context.RegistrationsFor(flow.WorkflowId).Count > 0)
                {
                    continue;
                }

                var table = flow.DataverseTrigger.TableName;
                var unlinked = context.UnlinkedRegistrationsOn(table);
                AuditFinding finding;
                if (unlinked.Count == 0)
                {
                    finding = Finding.For(
                        RuleId, Severity.Critical, FindingStatus.Confirmed, flow, null,
                        Title,
                        string.Format("The flow is On and triggers on table '{0}', but Dataverse has no trigger registration for it, so it can't start. This happens when a registration is deleted or isn't recreated after a solution import.", table),
                        "Turn the flow off and on again (as an active, licensed account), then check that a registration exists and test with a new row.");
                }
                else
                {
                    finding = Finding.For(
                        RuleId, Severity.Warning, FindingStatus.Unverified, flow, null,
                        "Trigger registration not found by name",
                        string.Format("No trigger registration is named after this flow. {0} registration(s) on table '{1}' use an older name format the tool can't link to a flow; one of them may belong to this flow.", unlinked.Count, table),
                        "Check the Triggers tab for the registrations on this table. If the flow doesn't run, turn it off and on again as an active, licensed account.");
                    finding.Evidence["unlinkedRegistrations"] = unlinked.Count.ToString(CultureInfo.InvariantCulture);
                }

                finding.SubjectKey = "trigger";
                finding.Evidence["table"] = table;
                finding.Evidence["event"] = DataverseTriggerInfo.MessageName(flow.DataverseTrigger.Message);
                yield return finding;
            }
        }
    }

    /// <summary>FHRC017 - the trigger registration of an On flow is owned by a disabled user.</summary>
    public sealed class TriggerOwnerDisabledRule : IAuditRule
    {
        public string RuleId { get { return "FHRC017"; } }
        public string Title { get { return "Trigger owned by a disabled user"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            if (!context.TriggerRegistrationsChecked)
            {
                yield break;
            }

            foreach (var flow in context.Flows.Where(f => f.State == FlowState.On))
            {
                foreach (var registration in context.RegistrationsFor(flow.WorkflowId).Where(r => r.OwnerIsDisabled == true))
                {
                    var finding = Finding.For(
                        RuleId, Severity.Critical, FindingStatus.Confirmed, flow, null,
                        Title,
                        string.Format("The flow's trigger registration on table '{0}' belongs to '{1}', whose account is disabled. Dataverse can't deliver events through it, so the flow doesn't start (the System Job fails with \"The specified user ... is disabled\"). Changing the flow owner doesn't fix this: the registration keeps its own owner.", registration.EntityName, registration.OwnerName),
                        TriggerText.FixSteps);
                    finding.SubjectKey = registration.Id.ToString("D");
                    TriggerText.AddEvidence(finding, registration);
                    yield return finding;
                }
            }
        }
    }

    /// <summary>
    /// FHRC018 - the trigger registration of an On flow is owned by an enabled account that is
    /// unlicensed or in a special access mode (Administrative, Support user, Delegated admin).
    /// Seen in practice: events stop silently and no error is logged.
    /// </summary>
    public sealed class TriggerOwnerUnlicensedRule : IAuditRule
    {
        public string RuleId { get { return "FHRC018"; } }
        public string Title { get { return "Trigger owned by an unlicensed or administrative account"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            if (!context.TriggerRegistrationsChecked)
            {
                yield break;
            }

            foreach (var flow in context.Flows.Where(f => f.State == FlowState.On))
            {
                foreach (var registration in context.RegistrationsFor(flow.WorkflowId).Where(r => r.OwnerIsUnlicensedOrAdministrative))
                {
                    var finding = Finding.For(
                        RuleId, Severity.High, FindingStatus.Confirmed, flow, null,
                        Title,
                        string.Format("The flow's trigger registration on table '{0}' belongs to '{1}' ({2}). Such registrations can stop delivering events without any error: the flow stays On, but never runs.", registration.EntityName, registration.OwnerName, registration.OwnerState),
                        TriggerText.FixSteps + " Turning the flow off and on alone may not be enough here, because the old registration stays while its owner is enabled.");
                    finding.SubjectKey = registration.Id.ToString("D");
                    TriggerText.AddEvidence(finding, registration);
                    yield return finding;
                }
            }
        }
    }

    /// <summary>FHRC019 - more than one active trigger registration for the same flow: it may run twice per change.</summary>
    public sealed class DuplicateTriggerRegistrationRule : IAuditRule
    {
        public string RuleId { get { return "FHRC019"; } }
        public string Title { get { return "Duplicate trigger registrations"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            if (!context.TriggerRegistrationsChecked)
            {
                yield break;
            }

            foreach (var flow in context.Flows.Where(f => f.State == FlowState.On))
            {
                var registrations = context.RegistrationsFor(flow.WorkflowId);
                if (registrations.Count < 2)
                {
                    continue;
                }

                var finding = Finding.For(
                    RuleId, Severity.Warning, FindingStatus.Confirmed, flow, null,
                    Title,
                    string.Format("The flow has {0} active trigger registrations, so one change can start it {0} times (duplicate records, double emails).", registrations.Count),
                    "Turn the flow off, delete all its trigger registrations, then turn it on again so that exactly one is created.");
                finding.SubjectKey = "trigger";
                finding.Evidence["registrations"] = string.Join(", ", registrations.Select(r => r.Id.ToString("D") + " (" + r.OwnerName + ")"));
                yield return finding;
            }
        }
    }

    /// <summary>FHRC020 - the trigger only fires for rows owned by one user (scope = User).</summary>
    public sealed class TriggerScopeUserRule : IAuditRule
    {
        public string RuleId { get { return "FHRC020"; } }
        public string Title { get { return "Trigger only fires for one user's rows"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var flow in TriggerText.OnFlowsWithDataverseTrigger(context))
            {
                var registration = context.RegistrationsFor(flow.WorkflowId).FirstOrDefault(r => r.Scope == 1);
                if (flow.DataverseTrigger.Scope != 1 && registration == null)
                {
                    continue;
                }

                var owner = registration != null ? registration.OwnerName : "the user who turned the flow on";
                var finding = Finding.For(
                    RuleId, Severity.Info, FindingStatus.Confirmed, flow, null,
                    Title,
                    string.Format("The trigger's scope is User: only rows on table '{0}' owned by {1} start the flow. Rows created by other users or integrations never do.", flow.DataverseTrigger.TableName, owner),
                    "If the flow should run for everyone's rows, set the trigger's Scope to Organization.");
                finding.SubjectKey = "trigger-scope";
                finding.Evidence["table"] = flow.DataverseTrigger.TableName;
                finding.Evidence["scope"] = "User";
                yield return finding;
            }
        }
    }

    /// <summary>FHRC021 - a trigger condition can never be true, so the flow never runs and nothing appears in run history.</summary>
    public sealed class TriggerConditionAlwaysFalseRule : IAuditRule
    {
        public string RuleId { get { return "FHRC021"; } }
        public string Title { get { return "Trigger condition is always false"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var flow in context.Flows.Where(f => f.State == FlowState.On))
            {
                var condition = flow.TriggerConditions.FirstOrDefault(FlowDefinitionParser.IsAlwaysFalse);
                if (condition == null)
                {
                    continue;
                }

                var finding = Finding.For(
                    RuleId, Severity.High, FindingStatus.Confirmed, flow, null,
                    Title,
                    string.Format("The trigger condition '{0}' can never be true, so the flow never starts. Skipped trigger checks don't appear as runs.", condition),
                    "Open the trigger's Settings > Trigger conditions and fix or remove the condition.");
                finding.SubjectKey = "trigger-condition";
                finding.Evidence["condition"] = condition;
                yield return finding;
            }
        }
    }

    /// <summary>
    /// FHRC022 - an On flow is owned by an enabled user account without a licence in this environment.
    /// Automated flows use their owner's licence; premium flows whose owner lost the licence are slowed
    /// down and turned off after 14 days.
    /// </summary>
    public sealed class OwnerNotLicensedRule : IAuditRule
    {
        public string RuleId { get { return "FHRC022"; } }
        public string Title { get { return "Flow owner has no licence"; } }

        public IEnumerable<AuditFinding> Evaluate(AuditContext context)
        {
            foreach (var flow in context.Flows.Where(f =>
                f.State == FlowState.On
                && string.Equals(f.OwnerType, "systemuser", StringComparison.OrdinalIgnoreCase)
                && f.OwnerIsDisabled != true
                && f.OwnerIsApplicationUser != true
                && f.OwnerAccessMode != 4
                && f.OwnerIsLicensed == false))
            {
                var finding = Finding.For(
                    RuleId, Severity.Warning, FindingStatus.Unverified, flow, null,
                    Title,
                    string.Format("The owner '{0}' has no licence in this environment. Automated and scheduled flows run on their owner's licence; a premium flow (for example one using Dataverse) whose owner has no Premium licence is slowed down and turned off after 14 days.", flow.OwnerName),
                    "Give the owner a Power Automate Premium licence, assign a Process licence to the flow, or change the owner to a licensed service account.");
                finding.Evidence["ownerIsLicensed"] = "false";
                finding.Evidence["ownerAccessMode"] = TriggerRegistrationInfo.AccessModeName(flow.OwnerAccessMode);
                yield return finding;
            }
        }
    }
}
