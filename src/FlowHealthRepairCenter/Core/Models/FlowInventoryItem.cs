using System;
using System.Collections.Generic;

namespace FlowHealthRepairCenter.Core.Models
{
    /// <summary>A cloud flow (workflow row with category = 5) as seen by the audit.</summary>
    public sealed class FlowInventoryItem
    {
        public FlowInventoryItem()
        {
            Solutions = new List<string>();
            References = new List<FlowReferenceUsage>();
            ChildFlowIds = new List<Guid>();
            TriggerConditions = new List<string>();
            State = FlowState.Unknown;
        }

        public Guid WorkflowId { get; set; }
        public string Name { get; set; }
        public FlowState State { get; set; }
        public int? StatusCode { get; set; }
        public DateTime? ModifiedOn { get; set; }
        public bool IsManaged { get; set; }

        public Guid? OwnerId { get; set; }
        public string OwnerName { get; set; }

        /// <summary>"systemuser" or "team".</summary>
        public string OwnerType { get; set; }

        /// <summary>Null when the owner is a team or the value could not be read.</summary>
        public bool? OwnerIsDisabled { get; set; }

        /// <summary>systemuser.islicensed of the owner; null for teams or when unknown.</summary>
        public bool? OwnerIsLicensed { get; set; }

        /// <summary>systemuser.accessmode of the owner (see <see cref="TriggerRegistrationInfo.AccessModeName"/>).</summary>
        public int? OwnerAccessMode { get; set; }

        /// <summary>True when the owner is an application user (service principal).</summary>
        public bool? OwnerIsApplicationUser { get; set; }

        /// <summary>Unique names of the (non-system) solutions that contain this flow.</summary>
        public List<string> Solutions { get; private set; }

        /// <summary>Connector entries parsed from the flow definition (clientdata).</summary>
        public List<FlowReferenceUsage> References { get; private set; }

        /// <summary>Child flows this flow calls ("Run a Child Flow"). They must be on for this flow to run.</summary>
        public List<Guid> ChildFlowIds { get; private set; }

        /// <summary>The Dataverse "When a row is added, modified or deleted" trigger, if the flow has one.</summary>
        public DataverseTriggerInfo DataverseTrigger { get; set; }

        /// <summary>Trigger conditions (expressions) of the flow's trigger(s), from the trigger settings.</summary>
        public List<string> TriggerConditions { get; private set; }

        public bool DefinitionLoaded { get; set; }

        /// <summary>Set when the definition was empty or could not be parsed.</summary>
        public string DefinitionError { get; set; }
    }
}
