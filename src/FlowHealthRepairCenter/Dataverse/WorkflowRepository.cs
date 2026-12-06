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
    /// Read-only access to cloud flows stored in the Dataverse workflow table.
    /// Cloud flows are rows with category = 5 (Modern Flow) and type = 1 (Definition).
    /// </summary>
    public sealed class WorkflowRepository
    {
        public const int CategoryModernFlow = 5;
        public const int TypeDefinition = 1;
        public const int ComponentTypeWorkflow = 29;

        private const string OwnerUserAlias = "owneruser";

        private readonly IOrganizationService _service;

        public WorkflowRepository(IOrganizationService service)
        {
            if (service == null)
            {
                throw new ArgumentNullException("service");
            }

            _service = service;
        }

        /// <summary>
        /// Lightweight inventory: no clientdata, so it stays fast for thousands of flows.
        /// </summary>
        /// <param name="solutionId">Only flows in this solution, or null for every cloud flow.</param>
        public List<FlowInventoryItem> GetCloudFlows(Guid? solutionId, CancellationToken cancellationToken, Action<int> onPageLoaded = null)
        {
            var query = new QueryExpression("workflow")
            {
                ColumnSet = new ColumnSet("workflowid", "name", "statecode", "statuscode", "modifiedon", "ownerid", "ismanaged")
            };
            query.Criteria.AddCondition("category", ConditionOperator.Equal, CategoryModernFlow);
            query.Criteria.AddCondition("type", ConditionOperator.Equal, TypeDefinition);
            query.AddOrder("name", OrderType.Ascending);
            query.AddOrder("workflowid", OrderType.Ascending);

            // Owner details (disabled users). Team-owned flows simply have no match.
            var owner = query.AddLink("systemuser", "owninguser", "systemuserid", JoinOperator.LeftOuter);
            owner.EntityAlias = OwnerUserAlias;
            owner.Columns = new ColumnSet("isdisabled", "islicensed", "accessmode", "applicationid");

            if (solutionId.HasValue)
            {
                var component = query.AddLink("solutioncomponent", "workflowid", "objectid", JoinOperator.Inner);
                component.LinkCriteria.AddCondition("solutionid", ConditionOperator.Equal, solutionId.Value);
                component.LinkCriteria.AddCondition("componenttype", ConditionOperator.Equal, ComponentTypeWorkflow);
            }

            var entities = QueryPaging.RetrieveAll(_service, query, cancellationToken, onPageLoaded);

            // Guard against duplicates if a join ever multiplies rows.
            return entities
                .GroupBy(e => e.Id)
                .Select(g => Map(g.First()))
                .ToList();
        }

        /// <summary>
        /// Adds the unique names of the non-system solutions that contain each flow.
        /// </summary>
        public void LoadSolutionMembership(IList<FlowInventoryItem> flows, CancellationToken cancellationToken)
        {
            if (flows == null || flows.Count == 0)
            {
                return;
            }

            var byId = flows.ToDictionary(f => f.WorkflowId);

            foreach (var batch in Batch(byId.Keys.ToList(), 200))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var query = new QueryExpression("solutioncomponent")
                {
                    ColumnSet = new ColumnSet("objectid")
                };
                query.Criteria.AddCondition("componenttype", ConditionOperator.Equal, ComponentTypeWorkflow);
                query.Criteria.AddCondition("objectid", ConditionOperator.In, batch.Cast<object>().ToArray());

                var solution = query.AddLink("solution", "solutionid", "solutionid", JoinOperator.Inner);
                solution.EntityAlias = "sol";
                solution.Columns = new ColumnSet("uniquename");
                solution.LinkCriteria.AddCondition("isvisible", ConditionOperator.Equal, true);

                foreach (var row in QueryPaging.RetrieveAll(_service, query, cancellationToken))
                {
                    var objectId = row.GetAttributeValue<Guid>("objectid");
                    var uniqueName = QueryPaging.GetAliased<string>(row, "sol", "uniquename");

                    FlowInventoryItem flow;
                    if (uniqueName == null
                        || SolutionRepository.SystemSolutionNames.Contains(uniqueName)
                        || !byId.TryGetValue(objectId, out flow))
                    {
                        continue;
                    }

                    if (!flow.Solutions.Contains(uniqueName, StringComparer.OrdinalIgnoreCase))
                    {
                        flow.Solutions.Add(uniqueName);
                    }
                }
            }
        }

        /// <summary>
        /// Loads clientdata (the flow definition) for the given flows in small batches,
        /// because definitions can be large.
        /// </summary>
        public Dictionary<Guid, string> GetDefinitions(IList<Guid> workflowIds, CancellationToken cancellationToken, int batchSize = 50, Action<int> onBatchLoaded = null)
        {
            var result = new Dictionary<Guid, string>();
            if (workflowIds == null || workflowIds.Count == 0)
            {
                return result;
            }

            foreach (var batch in Batch(workflowIds, batchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var query = new QueryExpression("workflow")
                {
                    ColumnSet = new ColumnSet("workflowid", "clientdata")
                };
                query.Criteria.AddCondition("workflowid", ConditionOperator.In, batch.Cast<object>().ToArray());

                foreach (var row in QueryPaging.RetrieveAll(_service, query, cancellationToken))
                {
                    result[row.Id] = row.GetAttributeValue<string>("clientdata");
                }

                if (onBatchLoaded != null)
                {
                    onBatchLoaded(result.Count);
                }
            }

            return result;
        }

        internal static FlowInventoryItem Map(Entity entity)
        {
            var owner = entity.GetAttributeValue<EntityReference>("ownerid");
            var state = QueryPaging.GetOptionValue(entity, "statecode");

            var item = new FlowInventoryItem
            {
                WorkflowId = entity.Id,
                Name = entity.GetAttributeValue<string>("name"),
                StatusCode = QueryPaging.GetOptionValue(entity, "statuscode"),
                ModifiedOn = entity.GetAttributeValue<DateTime?>("modifiedon"),
                IsManaged = entity.GetAttributeValue<bool>("ismanaged"),
                OwnerId = owner != null ? owner.Id : (Guid?)null,
                OwnerName = owner != null ? owner.Name : null,
                OwnerType = owner != null ? owner.LogicalName : null
            };

            item.State = state.HasValue && Enum.IsDefined(typeof(FlowState), state.Value)
                ? (FlowState)state.Value
                : FlowState.Unknown;

            if (owner != null && owner.LogicalName == "systemuser")
            {
                object raw;
                if (entity.Attributes.TryGetValue(OwnerUserAlias + ".isdisabled", out raw))
                {
                    var aliased = raw as AliasedValue;
                    var value = aliased != null ? aliased.Value : raw;
                    if (value is bool)
                    {
                        item.OwnerIsDisabled = (bool)value;
                    }
                }

                if (entity.Attributes.TryGetValue(OwnerUserAlias + ".islicensed", out raw))
                {
                    var aliased = raw as AliasedValue;
                    var value = aliased != null ? aliased.Value : raw;
                    if (value is bool)
                    {
                        item.OwnerIsLicensed = (bool)value;
                    }
                }

                item.OwnerAccessMode = TriggerRegistrationRepository.ToInt(entity, OwnerUserAlias + ".accessmode");
                var applicationId = QueryPaging.GetAliased<Guid>(entity, OwnerUserAlias, "applicationid");
                item.OwnerIsApplicationUser = applicationId != Guid.Empty;
            }

            return item;
        }

        private static IEnumerable<List<T>> Batch<T>(IList<T> source, int size)
        {
            for (var i = 0; i < source.Count; i += size)
            {
                yield return source.Skip(i).Take(size).ToList();
            }
        }
    }
}
