using System;
using System.Collections.Generic;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Repair
{
    /// <summary>
    /// Builds repair items from an audit snapshot. Planning never touches Dataverse; it only
    /// describes changes. Changing which reference a flow uses (editing the flow definition) is
    /// deliberately not offered.
    /// </summary>
    public static class RepairPlanner
    {
        public static RepairPlan CreatePlan(AuditSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException("snapshot");

            return new RepairPlan
            {
                SnapshotId = snapshot.SnapshotId,
                OrganizationId = snapshot.OrganizationId,
                EnvironmentName = snapshot.EnvironmentName,
                EnvironmentUrl = snapshot.EnvironmentUrl
            };
        }

        /// <summary>
        /// Connections that could replace the one bound to <paramref name="reference"/>: same connector,
        /// different connection. Working connections from the API come first.
        /// </summary>
        public static IReadOnlyList<ConnectionCandidate> GetCandidates(
            AuditSnapshot snapshot,
            ConnectionReferenceInfo reference,
            IEnumerable<ConnectionStatusInfo> knownConnections)
        {
            if (snapshot == null) throw new ArgumentNullException("snapshot");
            if (reference == null) throw new ArgumentNullException("reference");

            var connector = reference.ConnectorName;
            var current = Normalize(reference.ConnectionId);
            var result = new List<ConnectionCandidate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var connection in knownConnections ?? Enumerable.Empty<ConnectionStatusInfo>())
            {
                if (!SameConnector(connection.ApiName, connector)) continue;
                var name = Normalize(connection.ConnectionName);
                if (name.Length == 0 || name.Equals(current, StringComparison.OrdinalIgnoreCase) || !seen.Add(name)) continue;

                result.Add(new ConnectionCandidate
                {
                    ConnectionName = name,
                    ConnectorName = connection.ApiName,
                    DisplayName = connection.DisplayName,
                    Source = ConnectionCandidateSource.ManagementApi,
                    HealthState = connection.State,
                    Detail = connection.State == ConnectionHealthState.Error ? connection.ErrorMessage ?? connection.StatusText : connection.CreatedBy
                });
            }

            foreach (var other in snapshot.ConnectionReferences)
            {
                if (other.Id == reference.Id || !other.IsBound || !SameConnector(other.ConnectorName, connector)) continue;
                var name = Normalize(other.ConnectionId);
                if (name.Equals(current, StringComparison.OrdinalIgnoreCase) || !seen.Add(name)) continue;

                result.Add(new ConnectionCandidate
                {
                    ConnectionName = name,
                    ConnectorName = other.ConnectorName,
                    DisplayName = null,
                    Source = ConnectionCandidateSource.OtherReference,
                    HealthState = other.HealthState,
                    Detail = "bound to " + other.LogicalName
                });
            }

            return result
                .OrderBy(c => c.HealthState == ConnectionHealthState.Connected ? 0 : c.HealthState == ConnectionHealthState.Error ? 2 : 1)
                .ThenBy(c => c.Source)
                .ThenBy(c => c.DisplayName ?? c.ConnectionName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static RepairItem PlanRebind(AuditSnapshot snapshot, ConnectionReferenceInfo reference, ConnectionCandidate target)
        {
            if (snapshot == null) throw new ArgumentNullException("snapshot");
            if (reference == null) throw new ArgumentNullException("reference");
            if (target == null) throw new ArgumentNullException("target");

            var item = new RepairItem
            {
                ActionType = RepairActionType.RebindConnectionReference,
                TargetId = reference.Id,
                TargetName = reference.LogicalName,
                BeforeValue = Normalize(reference.ConnectionId),
                AfterValue = Normalize(target.ConnectionName),
                ConnectorName = reference.ConnectorName,
                TargetConnection = target
            };

            item.ImpactedFlows.AddRange(FlowsUsing(snapshot, reference.LogicalName));
            return item;
        }

        public static RepairItem PlanFlowState(AuditSnapshot snapshot, FlowInventoryItem flow, FlowState desired)
        {
            if (snapshot == null) throw new ArgumentNullException("snapshot");
            if (flow == null) throw new ArgumentNullException("flow");
            if (desired != FlowState.On && desired != FlowState.Off)
            {
                throw new ArgumentException("Only On and Off can be planned.", "desired");
            }

            var item = new RepairItem
            {
                ActionType = desired == FlowState.On ? RepairActionType.TurnFlowOn : RepairActionType.TurnFlowOff,
                TargetId = flow.WorkflowId,
                TargetName = flow.Name,
                BeforeValue = flow.State.ToString(),
                AfterValue = desired.ToString()
            };
            item.ImpactedFlows.Add(flow.Name);
            return item;
        }

        /// <summary>Adds the item, replacing an earlier item for the same target and kind of change.</summary>
        public static void AddOrReplace(RepairPlan plan, RepairItem item)
        {
            if (plan == null) throw new ArgumentNullException("plan");
            if (item == null) throw new ArgumentNullException("item");

            var isFlowState = item.ActionType != RepairActionType.RebindConnectionReference;
            plan.Items.RemoveAll(existing =>
                existing.TargetId == item.TargetId
                && (existing.ActionType != RepairActionType.RebindConnectionReference) == isFlowState);
            plan.Items.Add(item);
        }

        /// <summary>
        /// Orders flow on/off items so dependencies work: child flows are turned on before the flows
        /// that call them, and parents are turned off before their children. Rebind items run first.
        /// Cycles (which Power Automate does not allow anyway) keep their original order.
        /// </summary>
        public static void OrderForExecution(RepairPlan plan, AuditSnapshot snapshot)
        {
            if (plan == null) throw new ArgumentNullException("plan");

            var children = new Dictionary<Guid, List<Guid>>();
            if (snapshot != null)
            {
                foreach (var flow in snapshot.Flows)
                {
                    children[flow.WorkflowId] = flow.ChildFlowIds.ToList();
                }
            }

            var rebinds = plan.Items.Where(i => i.ActionType == RepairActionType.RebindConnectionReference).ToList();
            var turnOn = TopologicalChildrenFirst(plan.Items.Where(i => i.ActionType == RepairActionType.TurnFlowOn).ToList(), children);
            var turnOff = TopologicalChildrenFirst(plan.Items.Where(i => i.ActionType == RepairActionType.TurnFlowOff).ToList(), children);
            turnOff.Reverse();

            plan.Items.Clear();
            plan.Items.AddRange(rebinds);
            plan.Items.AddRange(turnOff);
            plan.Items.AddRange(turnOn);
        }

        private static List<RepairItem> TopologicalChildrenFirst(List<RepairItem> items, Dictionary<Guid, List<Guid>> children)
        {
            var byTarget = items.GroupBy(i => i.TargetId).ToDictionary(g => g.Key, g => g.First());
            var result = new List<RepairItem>();
            var done = new HashSet<Guid>();
            var visiting = new HashSet<Guid>();

            Action<Guid> visit = null;
            visit = id =>
            {
                if (done.Contains(id) || visiting.Contains(id)) return;
                visiting.Add(id);

                List<Guid> kids;
                if (children.TryGetValue(id, out kids))
                {
                    foreach (var kid in kids.Where(byTarget.ContainsKey))
                    {
                        visit(kid);
                    }
                }

                visiting.Remove(id);
                done.Add(id);
                result.Add(byTarget[id]);
            };

            foreach (var item in items)
            {
                visit(item.TargetId);
            }

            return result;
        }

        /// <summary>
        /// Builds a plan that reverses the successful items of an execution. It must go through
        /// preflight and approval like any other plan.
        /// </summary>
        public static RepairPlan CreateRollbackPlan(RepairExecutionResult execution)
        {
            if (execution == null) throw new ArgumentNullException("execution");

            var plan = new RepairPlan
            {
                SnapshotId = execution.SnapshotId,
                OrganizationId = execution.OrganizationId,
                EnvironmentName = execution.EnvironmentName,
                EnvironmentUrl = execution.EnvironmentUrl
            };

            foreach (var result in execution.Items.Where(r => r.Status == RepairItemStatus.Succeeded))
            {
                var item = new RepairItem
                {
                    TargetId = result.TargetId,
                    TargetName = result.TargetName,
                    BeforeValue = result.ObservedValue ?? result.RequestedValue,
                    AfterValue = result.BeforeValue,
                    Message = "Rollback of execution " + execution.ExecutionId.ToString("D")
                };

                if (result.ActionType == RepairActionType.RebindConnectionReference)
                {
                    if (string.IsNullOrEmpty(result.BeforeValue))
                    {
                        // There was no connection before; "unbinding" is not a repair, so it is not offered.
                        continue;
                    }

                    item.ActionType = RepairActionType.RebindConnectionReference;
                    item.ConnectorName = result.ConnectorName;
                    item.TargetConnection = new ConnectionCandidate
                    {
                        ConnectionName = result.BeforeValue,
                        ConnectorName = result.ConnectorName,
                        Source = ConnectionCandidateSource.PreviousValue,
                        HealthState = ConnectionHealthState.NotChecked,
                        Detail = "connection before execution " + execution.ExecutionId.ToString("D")
                    };
                }
                else
                {
                    item.ActionType = result.ActionType == RepairActionType.TurnFlowOn ? RepairActionType.TurnFlowOff : RepairActionType.TurnFlowOn;
                    item.ImpactedFlows.Add(result.TargetName);
                }

                plan.Items.Add(item);
            }

            return plan;
        }

        internal static IEnumerable<string> FlowsUsing(AuditSnapshot snapshot, string logicalName)
        {
            return snapshot.Flows
                .Where(f => f.References.Any(r =>
                    r.Kind == ReferenceUsageKind.ConnectionReference
                    && string.Equals(r.ConnectionReferenceLogicalName, logicalName, StringComparison.OrdinalIgnoreCase)))
                .Select(f => f.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
        }

        internal static string Normalize(string value)
        {
            return (value ?? string.Empty).Trim();
        }

        internal static bool SameConnector(string a, string b)
        {
            return !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
