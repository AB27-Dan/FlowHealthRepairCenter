using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace FlowHealthRepairCenter.Dataverse
{
    /// <summary>
    /// Read-only access to Dataverse trigger registrations (callbackregistration) and their owners.
    /// The callback URL column is never read.
    /// </summary>
    public sealed class TriggerRegistrationRepository
    {
        private readonly IOrganizationService _service;

        public TriggerRegistrationRepository(IOrganizationService service)
        {
            if (service == null) throw new ArgumentNullException("service");
            _service = service;
        }

        /// <summary>Active (not soft-deleted) registrations, with owner state filled in.</summary>
        public List<TriggerRegistrationInfo> GetActive(CancellationToken cancellationToken)
        {
            var query = new QueryExpression("callbackregistration")
            {
                ColumnSet = new ColumnSet(
                    "callbackregistrationid", "name", "entityname", "sdkmessagename", "scope",
                    "filterexpression", "filteringattributes", "softdeletestatus", "createdon", "modifiedon", "ownerid")
            };
            query.Criteria.AddCondition("softdeletestatus", ConditionOperator.Equal, 0);
            query.AddOrder("entityname", OrderType.Ascending);
            query.AddOrder("modifiedon", OrderType.Descending);

            var registrations = QueryPaging.RetrieveAll(_service, query, cancellationToken)
                .Select(Map)
                .ToList();

            LoadOwners(registrations, cancellationToken);
            return registrations;
        }

        internal static TriggerRegistrationInfo Map(Entity row)
        {
            var owner = row.GetAttributeValue<EntityReference>("ownerid");
            var name = row.GetAttributeValue<string>("name");
            return new TriggerRegistrationInfo
            {
                Id = row.Id,
                Name = name,
                EntityName = row.GetAttributeValue<string>("entityname"),
                SdkMessageName = row.GetAttributeValue<string>("sdkmessagename"),
                Scope = ToInt(row, "scope"),
                FilterExpression = row.GetAttributeValue<string>("filterexpression"),
                FilteringAttributes = row.GetAttributeValue<string>("filteringattributes"),
                CreatedOn = row.GetAttributeValue<DateTime?>("createdon"),
                ModifiedOn = row.GetAttributeValue<DateTime?>("modifiedon"),
                OwnerId = owner != null ? owner.Id : (Guid?)null,
                OwnerName = owner != null ? owner.Name : null,
                WorkflowId = TriggerRegistrationInfo.ParseFlowId(name)
            };
        }

        private void LoadOwners(List<TriggerRegistrationInfo> registrations, CancellationToken cancellationToken)
        {
            var ids = registrations.Where(r => r.OwnerId.HasValue).Select(r => r.OwnerId.Value).Distinct().ToList();
            var users = new Dictionary<Guid, Entity>();
            for (var i = 0; i < ids.Count; i += 200)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var query = new QueryExpression("systemuser")
                {
                    ColumnSet = new ColumnSet("systemuserid", "fullname", "isdisabled", "islicensed", "accessmode", "applicationid")
                };
                query.Criteria.AddCondition("systemuserid", ConditionOperator.In, ids.Skip(i).Take(200).Cast<object>().ToArray());
                foreach (var user in QueryPaging.RetrieveAll(_service, query, cancellationToken))
                {
                    users[user.Id] = user;
                }
            }

            foreach (var registration in registrations)
            {
                Entity user;
                if (!registration.OwnerId.HasValue || !users.TryGetValue(registration.OwnerId.Value, out user))
                {
                    continue;
                }

                registration.OwnerName = user.GetAttributeValue<string>("fullname") ?? registration.OwnerName;
                registration.OwnerIsDisabled = user.GetAttributeValue<bool?>("isdisabled");
                registration.OwnerIsLicensed = user.GetAttributeValue<bool?>("islicensed");
                registration.OwnerAccessMode = ToInt(user, "accessmode");
                var applicationId = user.GetAttributeValue<Guid?>("applicationid");
                registration.OwnerIsApplicationUser = applicationId.HasValue && applicationId.Value != Guid.Empty;
            }
        }

        internal static int? ToInt(Entity row, string attribute)
        {
            object raw;
            if (!row.Attributes.TryGetValue(attribute, out raw) || raw == null)
            {
                return null;
            }

            var aliased = raw as AliasedValue;
            var value = aliased != null ? aliased.Value : raw;
            var option = value as OptionSetValue;
            if (option != null) return option.Value;
            if (value is int) return (int)value;
            return null;
        }
    }
}
