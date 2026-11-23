using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace FlowHealthRepairCenter.Dataverse
{
    /// <summary>Read-only access to the Dataverse connectionreference table.</summary>
    public sealed class ConnectionReferenceRepository
    {
        private readonly IOrganizationService _service;

        public ConnectionReferenceRepository(IOrganizationService service)
        {
            if (service == null)
            {
                throw new ArgumentNullException("service");
            }

            _service = service;
        }

        public IReadOnlyList<ConnectionReferenceInfo> GetAll(CancellationToken cancellationToken)
        {
            var query = new QueryExpression("connectionreference")
            {
                ColumnSet = new ColumnSet(
                    "connectionreferenceid",
                    "connectionreferencelogicalname",
                    "connectionreferencedisplayname",
                    "connectorid",
                    "connectionid",
                    "statecode",
                    "ismanaged",
                    "modifiedon")
            };
            query.AddOrder("connectionreferencelogicalname", OrderType.Ascending);

            return QueryPaging.RetrieveAll(_service, query, cancellationToken)
                .Select(Map)
                .ToList();
        }

        internal static ConnectionReferenceInfo Map(Entity entity)
        {
            var state = QueryPaging.GetOptionValue(entity, "statecode");
            return new ConnectionReferenceInfo
            {
                Id = entity.Id,
                LogicalName = entity.GetAttributeValue<string>("connectionreferencelogicalname"),
                DisplayName = entity.GetAttributeValue<string>("connectionreferencedisplayname"),
                ConnectorId = entity.GetAttributeValue<string>("connectorid"),
                ConnectionId = entity.GetAttributeValue<string>("connectionid"),
                IsActive = !state.HasValue || state.Value == 0,
                IsManaged = entity.GetAttributeValue<bool>("ismanaged"),
                ModifiedOn = entity.GetAttributeValue<DateTime?>("modifiedon"),
                RowVersion = entity.RowVersion
            };
        }
    }
}
