using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Repair
{
    public sealed class ExecutionIdentity
    {
        public Guid UserId { get; set; }
        public string UserName { get; set; }
        public string ToolVersion { get; set; }
    }

    /// <summary>
    /// Applies approved, Ready plan items one at a time:
    /// re-read -> compare with the approved state -> write once -> verify by re-reading.
    /// Writes are never retried: when the outcome is unclear the item is reported as Uncertain.
    /// </summary>
    public sealed class RepairExecutor
    {
        public const int VerifyAttempts = 4;

        private readonly IRepairGateway _gateway;
        private readonly Action<TimeSpan, CancellationToken> _wait;
        private readonly TimeSpan _verifyDelay;

        public RepairExecutor(IRepairGateway gateway, Action<TimeSpan, CancellationToken> wait = null, TimeSpan? verifyDelay = null)
        {
            if (gateway == null) throw new ArgumentNullException("gateway");

            _gateway = gateway;
            _wait = wait ?? ((delay, token) => token.WaitHandle.WaitOne(delay));
            _verifyDelay = verifyDelay ?? TimeSpan.FromSeconds(2);
        }

        public RepairExecutionResult Execute(
            RepairPlan plan,
            ICollection<Guid> approvedItemIds,
            ExecutionIdentity identity,
            CancellationToken cancellationToken,
            Action<int, string> progress = null)
        {
            if (plan == null) throw new ArgumentNullException("plan");
            if (approvedItemIds == null) throw new ArgumentNullException("approvedItemIds");

            var report = progress ?? ((p, m) => { });
            var result = new RepairExecutionResult
            {
                PlanId = plan.PlanId,
                SnapshotId = plan.SnapshotId,
                OrganizationId = plan.OrganizationId,
                EnvironmentName = plan.EnvironmentName,
                EnvironmentUrl = plan.EnvironmentUrl,
                AllowUnverifiedTargets = plan.AllowUnverifiedTargets,
                ExecutedByUserId = identity != null ? identity.UserId : Guid.Empty,
                ExecutedBy = identity != null ? identity.UserName : null,
                ToolVersion = identity != null ? identity.ToolVersion : null,
                StartedUtc = DateTime.UtcNow
            };

            var executable = plan.Items.Where(i => approvedItemIds.Contains(i.ItemId) && i.Status == RepairItemStatus.Ready).ToList();

            // Defence in depth: refuse to run against another organization even if preflight was skipped.
            Guid organizationId;
            try
            {
                organizationId = _gateway.GetOrganizationId();
            }
            catch (Exception ex)
            {
                foreach (var item in plan.Items)
                {
                    result.Items.Add(Skip(item, "Not executed: could not identify the organization (" + ex.Message + ")."));
                }
                result.CompletedUtc = DateTime.UtcNow;
                return result;
            }

            if (plan.OrganizationId == Guid.Empty || organizationId != plan.OrganizationId)
            {
                foreach (var item in plan.Items)
                {
                    result.Items.Add(Skip(item, "Not executed: connected to a different organization than the plan."));
                }
                result.CompletedUtc = DateTime.UtcNow;
                return result;
            }

            var done = 0;
            foreach (var item in plan.Items)
            {
                if (!executable.Contains(item))
                {
                    var reason = !approvedItemIds.Contains(item.ItemId)
                        ? "Not approved."
                        : "Not executed: status was " + item.Status + ".";
                    result.Items.Add(Skip(item, reason));
                    continue;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    result.Items.Add(Skip(item, "Cancelled before execution."));
                    continue;
                }

                report((int)(100.0 * done / executable.Count), item.Describe());
                var itemResult = ExecuteItem(item, cancellationToken);
                item.Status = itemResult.Status;
                item.Message = itemResult.Message;
                result.Items.Add(itemResult);
                done++;
            }

            report(100, "Execution finished.");
            result.CompletedUtc = DateTime.UtcNow;
            return result;
        }

        private RepairItemResult ExecuteItem(RepairItem item, CancellationToken cancellationToken)
        {
            var result = NewResult(item);
            result.StartedUtc = DateTime.UtcNow;

            string current;
            try
            {
                if (!TryRead(item, out current))
                {
                    return Finish(result, RepairItemStatus.Skipped, "Target no longer exists. Nothing was changed.");
                }
            }
            catch (Exception ex)
            {
                return Finish(result, RepairItemStatus.Failed, "Could not read the current state, nothing was changed: " + ex.Message);
            }

            if (!RepairPreflight.Same(current, item.BeforeValue))
            {
                result.ObservedValue = current;
                return Finish(result, RepairItemStatus.Skipped, string.Format("State changed after approval (now '{0}'). Nothing was changed; run a new audit.", current));
            }

            Exception writeError = null;
            try
            {
                Write(item);
            }
            catch (Exception ex)
            {
                writeError = ex;
            }

            for (var attempt = 1; attempt <= VerifyAttempts; attempt++)
            {
                string observed;
                try
                {
                    if (!TryRead(item, out observed))
                    {
                        return Finish(result, RepairItemStatus.Uncertain, "The target disappeared during verification.");
                    }
                }
                catch (Exception ex)
                {
                    return Finish(result, RepairItemStatus.Uncertain, "Could not verify the change: " + ex.Message + (writeError != null ? " Write error: " + writeError.Message : string.Empty));
                }

                result.ObservedValue = observed;

                if (RepairPreflight.Same(observed, item.AfterValue))
                {
                    return Finish(result, RepairItemStatus.Succeeded, writeError == null
                        ? "Changed and verified."
                        : "The write reported an error but the change is in place: " + writeError.Message);
                }

                if (writeError != null && RepairPreflight.Same(observed, item.BeforeValue))
                {
                    return Finish(result, RepairItemStatus.Failed, "Not changed: " + writeError.Message);
                }

                if (attempt < VerifyAttempts)
                {
                    _wait(_verifyDelay, cancellationToken);
                }
            }

            return Finish(result, RepairItemStatus.Uncertain, string.Format(
                "The change could not be confirmed (observed '{0}'). It may still be propagating; check again before retrying.{1}",
                result.ObservedValue,
                writeError != null ? " Write error: " + writeError.Message : string.Empty));
        }

        private bool TryRead(RepairItem item, out string value)
        {
            if (item.ActionType == RepairActionType.RebindConnectionReference)
            {
                var reference = _gateway.GetConnectionReference(item.TargetId);
                value = reference != null ? RepairPlanner.Normalize(reference.ConnectionId) : null;
                return reference != null;
            }

            var flow = _gateway.GetFlow(item.TargetId);
            value = flow != null ? flow.State.ToString() : null;
            return flow != null;
        }

        private void Write(RepairItem item)
        {
            switch (item.ActionType)
            {
                case RepairActionType.RebindConnectionReference:
                    _gateway.SetConnectionReferenceConnection(item.TargetId, item.AfterValue);
                    break;
                case RepairActionType.TurnFlowOn:
                    _gateway.SetFlowState(item.TargetId, FlowState.On);
                    break;
                case RepairActionType.TurnFlowOff:
                    _gateway.SetFlowState(item.TargetId, FlowState.Off);
                    break;
                default:
                    throw new NotSupportedException(item.ActionType.ToString());
            }
        }

        private static RepairItemResult NewResult(RepairItem item)
        {
            return new RepairItemResult
            {
                ItemId = item.ItemId,
                ActionType = item.ActionType,
                TargetId = item.TargetId,
                TargetName = item.TargetName,
                ConnectorName = item.ConnectorName,
                BeforeValue = item.BeforeValue,
                RequestedValue = item.AfterValue
            };
        }

        private static RepairItemResult Skip(RepairItem item, string message)
        {
            var result = NewResult(item);
            result.Status = RepairItemStatus.Skipped;
            result.Message = message;
            return result;
        }

        private static RepairItemResult Finish(RepairItemResult result, RepairItemStatus status, string message)
        {
            result.Status = status;
            result.Message = message;
            result.CompletedUtc = DateTime.UtcNow;
            return result;
        }
    }
}
