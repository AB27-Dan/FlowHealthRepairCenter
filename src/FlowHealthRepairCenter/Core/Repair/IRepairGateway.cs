using System;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.Core.Repair
{
    /// <summary>
    /// Everything the repair engine needs from Dataverse. Kept tiny so the planner, preflight and
    /// executor can be tested without an environment, and so the set of possible writes is explicit:
    /// only <see cref="SetConnectionReferenceConnection"/> and <see cref="SetFlowState"/> change data.
    /// </summary>
    public interface IRepairGateway
    {
        Guid GetOrganizationId();

        /// <summary>Returns null when the row does not exist.</summary>
        LiveConnectionReference GetConnectionReference(Guid id);

        /// <summary>Returns null when the row does not exist.</summary>
        LiveFlow GetFlow(Guid id);

        /// <summary>True when the connected user has write access to the row.</summary>
        bool CanWrite(string entityLogicalName, Guid id);

        /// <summary>WRITE: sets connectionreference.connectionid.</summary>
        void SetConnectionReferenceConnection(Guid id, string connectionId);

        /// <summary>WRITE: turns a cloud flow on or off.</summary>
        void SetFlowState(Guid id, FlowState state);
    }
}
