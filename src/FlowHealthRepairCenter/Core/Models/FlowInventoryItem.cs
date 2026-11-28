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

        /// <summary>Unique names of the (non-system) solutions that contain this flow.</summary>
        public List<string> Solutions { get; private set; }

        /// <summary>Connector entries parsed from the flow definition (clientdata).</summary>
        public List<FlowReferenceUsage> References { get; private set; }

        /// <summary>Child flows this flow calls ("Run a Child Flow"). They must be on for this flow to run.</summary>
        public List<Guid> ChildFlowIds { get; private set; }

        public bool DefinitionLoaded { get; set; }

        /// <summary>Set when the definition was empty or could not be parsed.</summary>
        public string DefinitionError { get; set; }
    }
}
