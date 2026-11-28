using System;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Repair
{
    /// <summary>
    /// Validates every plan item against live Dataverse state before approval. Read-only.
    /// An item becomes Ready only when every required check passed; a failed check blocks it and a
    /// required check that could not run makes it "manual intervention required".
    /// </summary>
    public static class RepairPreflight
    {
        public const string CheckEnvironment = "Same environment as the audit";
        public const string CheckExists = "Target still exists";
        public const string CheckUnchanged = "Unchanged since the audit";
        public const string CheckIsChange = "Change is not a no-op";
        public const string CheckConnector = "Connector is compatible";
        public const string CheckTargetUsable = "Target connection is usable";
        public const string CheckWriteAccess = "You have write access";
        public const string CheckImpact = "Impact on other flows";
        public const string CheckReferenceActive = "Reference is active";
        public const string CheckFlowIssues = "Flow has no blocking issues";
        public const string CheckTurnOffEffect = "Effect of turning off";
        public const string CheckChildFlows = "Child flows are on";
        public const string CheckCallers = "Flows that call this child flow";

        public static void Run(RepairPlan plan, AuditSnapshot snapshot, IRepairGateway gateway, CancellationToken cancellationToken)
        {
            if (plan == null) throw new ArgumentNullException("plan");
            if (gateway == null) throw new ArgumentNullException("gateway");

            PreflightCheck environment;
            try
            {
                var organizationId = gateway.GetOrganizationId();
                environment = plan.OrganizationId != Guid.Empty && organizationId == plan.OrganizationId
                    ? new PreflightCheck(CheckEnvironment, CheckOutcome.Passed, "Organization " + organizationId.ToString("D"))
                    : new PreflightCheck(CheckEnvironment, CheckOutcome.Failed, "The connected organization is not the one this plan was made for. Run a new audit.");
            }
            catch (Exception ex)
            {
                environment = new PreflightCheck(CheckEnvironment, CheckOutcome.NotChecked, "Could not identify the organization: " + ex.Message);
            }

            foreach (var item in plan.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                item.Checks.Clear();
                item.Checks.Add(environment);
                item.Message = null;

                try
                {
                    if (item.ActionType == RepairActionType.RebindConnectionReference)
                    {
                        CheckRebind(item, snapshot, gateway);
                    }
                    else
                    {
                        CheckFlowState(item, snapshot, gateway);
                        CheckDependencies(item, plan, snapshot);
                    }
                }
                catch (Exception ex)
                {
                    item.Checks.Add(new PreflightCheck("Preflight", CheckOutcome.NotChecked, "Preflight failed: " + ex.Message));
                }

                item.Status = Decide(item, plan.AllowUnverifiedTargets);
            }
        }

        internal static RepairItemStatus Decide(RepairItem item, bool allowUnverifiedTargets)
        {
            if (item.Checks.Any(c => c.Outcome == CheckOutcome.Failed))
            {
                item.Message = "Blocked: " + string.Join("; ", item.Checks.Where(c => c.Outcome == CheckOutcome.Failed).Select(c => c.Name));
                return RepairItemStatus.Blocked;
            }

            var unverified = item.Checks.Where(c => c.Required && c.Outcome == CheckOutcome.NotChecked).ToList();
            if (unverified.Count == 0)
            {
                item.Message = "Ready";
                return RepairItemStatus.Ready;
            }

            if (allowUnverifiedTargets && unverified.All(c => c.Name == CheckTargetUsable))
            {
                item.Message = "Ready (target connection not verified; allowed by plan option)";
                return RepairItemStatus.Ready;
            }

            item.Message = "Manual intervention required: could not verify " + string.Join("; ", unverified.Select(c => c.Name));
            return RepairItemStatus.ManualInterventionRequired;
        }

        private static void CheckRebind(RepairItem item, AuditSnapshot snapshot, IRepairGateway gateway)
        {
            var live = gateway.GetConnectionReference(item.TargetId);
            if (live == null)
            {
                item.Checks.Add(new PreflightCheck(CheckExists, CheckOutcome.Failed, "The connection reference no longer exists."));
                return;
            }

            item.Checks.Add(new PreflightCheck(CheckExists, CheckOutcome.Passed, live.LogicalName));

            var current = RepairPlanner.Normalize(live.ConnectionId);
            item.Checks.Add(Same(current, item.BeforeValue)
                ? new PreflightCheck(CheckUnchanged, CheckOutcome.Passed, "Current connection: " + Display(current))
                : new PreflightCheck(CheckUnchanged, CheckOutcome.Failed, string.Format("Connection changed since the audit ({0} -> {1}). Run a new audit.", Display(item.BeforeValue), Display(current))));

            item.Checks.Add(Same(current, item.AfterValue)
                ? new PreflightCheck(CheckIsChange, CheckOutcome.Failed, "The reference already uses this connection.")
                : new PreflightCheck(CheckIsChange, CheckOutcome.Passed, null));

            var liveConnector = ConnectionReferenceInfo.GetConnectorName(live.ConnectorId);
            var target = item.TargetConnection;
            var targetConnector = target != null ? target.ConnectorName : null;
            if (string.IsNullOrWhiteSpace(targetConnector) || string.IsNullOrWhiteSpace(liveConnector))
            {
                item.Checks.Add(new PreflightCheck(CheckConnector, CheckOutcome.NotChecked, "The connector of the target connection is unknown."));
            }
            else
            {
                item.Checks.Add(RepairPlanner.SameConnector(targetConnector, liveConnector)
                    ? new PreflightCheck(CheckConnector, CheckOutcome.Passed, liveConnector)
                    : new PreflightCheck(CheckConnector, CheckOutcome.Failed, string.Format("Reference is for '{0}' but the connection is for '{1}'.", liveConnector, targetConnector)));
            }

            var health = target != null ? target.HealthState : ConnectionHealthState.NotChecked;
            switch (health)
            {
                case ConnectionHealthState.Connected:
                    item.Checks.Add(new PreflightCheck(CheckTargetUsable, CheckOutcome.Passed, "Connected"));
                    break;
                case ConnectionHealthState.Error:
                case ConnectionHealthState.NotFound:
                    item.Checks.Add(new PreflightCheck(CheckTargetUsable, CheckOutcome.Failed, "The target connection is " + health + (target != null && !string.IsNullOrEmpty(target.Detail) ? ": " + target.Detail : string.Empty)));
                    break;
                default:
                    item.Checks.Add(new PreflightCheck(CheckTargetUsable, CheckOutcome.NotChecked, "Status of the target connection is unknown (sign in to Power Platform and re-run the audit to verify it)."));
                    break;
            }

            item.Checks.Add(live.IsActive
                ? new PreflightCheck(CheckReferenceActive, CheckOutcome.Passed, null, required: false)
                : new PreflightCheck(CheckReferenceActive, CheckOutcome.Warning, "The reference is inactive; flows will still not run until it is activated.", required: false));

            AddWriteCheck(item, gateway, "connectionreference");
            AddImpactCheck(item, snapshot);
        }

        private static void CheckFlowState(RepairItem item, AuditSnapshot snapshot, IRepairGateway gateway)
        {
            var live = gateway.GetFlow(item.TargetId);
            if (live == null)
            {
                item.Checks.Add(new PreflightCheck(CheckExists, CheckOutcome.Failed, "The flow no longer exists."));
                return;
            }

            item.Checks.Add(new PreflightCheck(CheckExists, CheckOutcome.Passed, live.Name));

            var current = live.State.ToString();
            item.Checks.Add(Same(current, item.BeforeValue)
                ? new PreflightCheck(CheckUnchanged, CheckOutcome.Passed, "Current state: " + current)
                : new PreflightCheck(CheckUnchanged, CheckOutcome.Failed, string.Format("State changed since the audit ({0} -> {1}). Run a new audit.", item.BeforeValue, current)));

            item.Checks.Add(Same(current, item.AfterValue)
                ? new PreflightCheck(CheckIsChange, CheckOutcome.Failed, "The flow is already " + current + ".")
                : new PreflightCheck(CheckIsChange, CheckOutcome.Passed, null));

            if (item.ActionType == RepairActionType.TurnFlowOn)
            {
                var blocking = snapshot == null
                    ? Enumerable.Empty<AuditFinding>()
                    : snapshot.Findings.Where(f => f.WorkflowId == item.TargetId && f.Severity >= Severity.High && f.RuleId != "FHRC005");

                var ids = blocking.Select(f => f.RuleId).Distinct().ToList();
                item.Checks.Add(ids.Count == 0
                    ? new PreflightCheck(CheckFlowIssues, CheckOutcome.Passed, snapshot != null && snapshot.ConnectionHealthChecked ? null : "Connection health was not checked; activation may still fail.")
                    : new PreflightCheck(CheckFlowIssues, CheckOutcome.Failed, "Fix these findings first: " + string.Join(", ", ids)));
            }
            else
            {
                item.Checks.Add(new PreflightCheck(CheckTurnOffEffect, CheckOutcome.Warning, "The flow stops triggering until it is turned on again.", required: false));
            }

            AddWriteCheck(item, gateway, "workflow");
        }

        /// <summary>
        /// Advisory checks for child flows: a parent cannot run while a child it calls is off, and
        /// turning a child off breaks the parents that call it. Items in the same plan count.
        /// </summary>
        private static void CheckDependencies(RepairItem item, RepairPlan plan, AuditSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            var flows = snapshot.Flows.GroupBy(f => f.WorkflowId).ToDictionary(g => g.Key, g => g.First());
            Func<Guid, FlowState> plannedState = id =>
            {
                var planned = plan.Items.FirstOrDefault(i => i.TargetId == id && i.ActionType != RepairActionType.RebindConnectionReference);
                if (planned != null) return planned.ActionType == RepairActionType.TurnFlowOn ? FlowState.On : FlowState.Off;
                FlowInventoryItem flow;
                return flows.TryGetValue(id, out flow) ? flow.State : FlowState.Unknown;
            };

            FlowInventoryItem self;
            if (!flows.TryGetValue(item.TargetId, out self))
            {
                return;
            }

            if (item.ActionType == RepairActionType.TurnFlowOn && self.ChildFlowIds.Count > 0)
            {
                var offChildren = self.ChildFlowIds
                    .Where(id => plannedState(id) != FlowState.On)
                    .Select(id => flows.ContainsKey(id) ? flows[id].Name : id.ToString("D"))
                    .ToList();

                item.Checks.Add(offChildren.Count == 0
                    ? new PreflightCheck(CheckChildFlows, CheckOutcome.Passed, "Calls " + self.ChildFlowIds.Count + " child flow(s); all on or turned on first.", required: false)
                    : new PreflightCheck(CheckChildFlows, CheckOutcome.Warning, "Child flow(s) not on: " + string.Join(", ", offChildren) + ". Turning on may fail; add them to the plan.", required: false));
            }

            if (item.ActionType == RepairActionType.TurnFlowOff)
            {
                var activeCallers = snapshot.Flows
                    .Where(f => f.ChildFlowIds.Contains(item.TargetId) && plannedState(f.WorkflowId) == FlowState.On)
                    .Select(f => f.Name)
                    .ToList();

                if (activeCallers.Count > 0)
                {
                    item.Checks.Add(new PreflightCheck(CheckCallers, CheckOutcome.Warning, "Still-active flows call this child flow and will fail: " + string.Join(", ", activeCallers), required: false));
                }
            }
        }

        private static void AddWriteCheck(RepairItem item, IRepairGateway gateway, string entity)
        {
            try
            {
                item.Checks.Add(gateway.CanWrite(entity, item.TargetId)
                    ? new PreflightCheck(CheckWriteAccess, CheckOutcome.Passed, null)
                    : new PreflightCheck(CheckWriteAccess, CheckOutcome.Failed, "You do not have write access to this " + entity + "."));
            }
            catch (Exception ex)
            {
                item.Checks.Add(new PreflightCheck(CheckWriteAccess, CheckOutcome.NotChecked, "Could not check privileges: " + ex.Message));
            }
        }

        private static void AddImpactCheck(RepairItem item, AuditSnapshot snapshot)
        {
            var full = snapshot != null && string.IsNullOrEmpty(snapshot.SolutionUniqueName);
            var scopeNote = full ? string.Empty : " Only flows in the audited solution were analysed; run an audit of all flows for the complete list.";
            const string appsNote = " Canvas apps that use the reference are not analysed.";

            if (item.ImpactedFlows.Count <= 1)
            {
                item.Checks.Add(new PreflightCheck(
                    CheckImpact,
                    full ? CheckOutcome.Passed : CheckOutcome.Warning,
                    (item.ImpactedFlows.Count == 0 ? "No audited flow uses this reference." : "Used by 1 flow: " + item.ImpactedFlows[0] + ".") + scopeNote + appsNote,
                    required: false));
                return;
            }

            // FHRC011: a shared reference changes every dependent flow at once.
            item.Checks.Add(new PreflightCheck(
                CheckImpact,
                CheckOutcome.Warning,
                string.Format("FHRC011 shared reference: changes {0} flows: {1}.{2}{3}", item.ImpactedFlows.Count, string.Join(", ", item.ImpactedFlows), scopeNote, appsNote),
                required: false));
        }

        internal static bool Same(string a, string b)
        {
            return string.Equals(RepairPlanner.Normalize(a), RepairPlanner.Normalize(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string Display(string value)
        {
            return string.IsNullOrEmpty(value) ? "(none)" : value;
        }
    }
}
