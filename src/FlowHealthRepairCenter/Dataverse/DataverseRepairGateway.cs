using System;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;
using Microsoft.Crm.Sdk;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace FlowHealthRepairCenter.Dataverse
{
    /// <summary>
    /// The only class in the tool that writes to Dataverse. It can change exactly two things:
    /// connectionreference.connectionid and a cloud flow's on/off state.
    /// </summary>
    public sealed class DataverseRepairGateway : IRepairGateway
    {
        private readonly IOrganizationService _service;
        private Guid? _userId;
        private Guid? _organizationId;

        public DataverseRepairGateway(IOrganizationService service)
        {
            if (service == null) throw new ArgumentNullException("service");
            _service = service;
        }

        public Guid GetOrganizationId()
        {
            EnsureIdentity();
            return _organizationId.Value;
        }

        public LiveConnectionReference GetConnectionReference(Guid id)
        {
            var query = new QueryExpression("connectionreference")
            {
                ColumnSet = new ColumnSet("connectionreferencelogicalname", "connectorid", "connectionid", "statecode"),
                TopCount = 1
            };
            query.Criteria.AddCondition("connectionreferenceid", ConditionOperator.Equal, id);

            var row = _service.RetrieveMultiple(query).Entities.FirstOrDefault();
            if (row == null)
            {
                return null;
            }

            var state = QueryPaging.GetOptionValue(row, "statecode");
            return new LiveConnectionReference
            {
                Id = row.Id,
                LogicalName = row.GetAttributeValue<string>("connectionreferencelogicalname"),
                ConnectorId = row.GetAttributeValue<string>("connectorid"),
                ConnectionId = row.GetAttributeValue<string>("connectionid"),
                IsActive = !state.HasValue || state.Value == 0
            };
        }

        public LiveFlow GetFlow(Guid id)
        {
            var query = new QueryExpression("workflow")
            {
                ColumnSet = new ColumnSet("name", "statecode"),
                TopCount = 1
            };
            query.Criteria.AddCondition("workflowid", ConditionOperator.Equal, id);
            query.Criteria.AddCondition("category", ConditionOperator.Equal, WorkflowRepository.CategoryModernFlow);

            var row = _service.RetrieveMultiple(query).Entities.FirstOrDefault();
            if (row == null)
            {
                return null;
            }

            var state = QueryPaging.GetOptionValue(row, "statecode");
            return new LiveFlow
            {
                Id = row.Id,
                Name = row.GetAttributeValue<string>("name"),
                State = state.HasValue && Enum.IsDefined(typeof(FlowState), state.Value) ? (FlowState)state.Value : FlowState.Unknown
            };
        }

        public bool CanWrite(string entityLogicalName, Guid id)
        {
            EnsureIdentity();
            var response = (RetrievePrincipalAccessResponse)_service.Execute(new RetrievePrincipalAccessRequest
            {
                Principal = new EntityReference("systemuser", _userId.Value),
                Target = new EntityReference(entityLogicalName, id)
            });

            return (response.AccessRights & AccessRights.WriteAccess) == AccessRights.WriteAccess;
        }

        public void SetConnectionReferenceConnection(Guid id, string connectionId)
        {
            if (string.IsNullOrWhiteSpace(connectionId))
            {
                throw new ArgumentException("A target connection is required.", "connectionId");
            }

            var update = new Entity("connectionreference", id);
            update["connectionid"] = connectionId.Trim();
            _service.Update(update);
        }

        public void SetFlowState(Guid id, FlowState state)
        {
            // Cloud flows: On = statecode 1 / statuscode 2 (Activated), Off = statecode 0 / statuscode 1 (Draft).
            var update = new Entity("workflow", id);
            switch (state)
            {
                case FlowState.On:
                    update["statecode"] = new OptionSetValue(1);
                    update["statuscode"] = new OptionSetValue(2);
                    break;
                case FlowState.Off:
                    update["statecode"] = new OptionSetValue(0);
                    update["statuscode"] = new OptionSetValue(1);
                    break;
                default:
                    throw new ArgumentException("Only On and Off are supported.", "state");
            }

            _service.Update(update);
        }

        private void EnsureIdentity()
        {
            if (_userId.HasValue && _organizationId.HasValue)
            {
                return;
            }

            var whoAmI = (WhoAmIResponse)_service.Execute(new WhoAmIRequest());
            _userId = whoAmI.UserId;
            _organizationId = whoAmI.OrganizationId;
        }
    }
}
