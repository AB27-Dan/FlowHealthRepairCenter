using System;

namespace FlowHealthRepairCenter.Core.Models
{
    /// <summary>
    /// One entry of properties.connectionReferences inside a flow definition.
    /// Describes which connector the flow uses and how it is bound.
    /// </summary>
    public sealed class FlowReferenceUsage
    {
        public Guid WorkflowId { get; set; }

        /// <summary>Key of the entry in the definition, e.g. "shared_office365" or "shared_office365_1".</summary>
        public string DefinitionKey { get; set; }

        /// <summary>Connector API name, e.g. "shared_commondataserviceforapps".</summary>
        public string ApiName { get; set; }

        public ReferenceUsageKind Kind { get; set; }

        /// <summary>Logical name of the Dataverse connection reference (when Kind = ConnectionReference).</summary>
        public string ConnectionReferenceLogicalName { get; set; }

        /// <summary>Connection name embedded in the definition (when Kind = EmbeddedConnection).</summary>
        public string EmbeddedConnectionName { get; set; }

        /// <summary>"embedded" or "invoker" when present in the definition.</summary>
        public string RuntimeSource { get; set; }
    }
}
