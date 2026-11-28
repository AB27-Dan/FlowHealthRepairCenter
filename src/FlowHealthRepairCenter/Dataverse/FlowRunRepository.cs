using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace FlowHealthRepairCenter.Dataverse
{
    public sealed class FlowRunQueryResult
    {
        public FlowRunQueryResult()
        {
            Runs = new List<RunRecord>();
        }

        public List<RunRecord> Runs { get; private set; }
        public bool Truncated { get; set; }
    }

    /// <summary>
    /// Read-only access to the Dataverse FlowRun elastic table (cloud flow run history for
    /// solution flows, retained 28 days by default). Needs no Power Platform sign-in.
    /// </summary>
    public sealed class FlowRunRepository
    {
        private const int PageSize = 5000;
        private readonly IOrganizationService _service;

        public FlowRunRepository(IOrganizationService service)
        {
            if (service == null) throw new ArgumentNullException("service");
            _service = service;
        }

        public FlowRunQueryResult GetRuns(DateTime fromUtc, int maxRows, CancellationToken cancellationToken, Action<int> onPage = null)
        {
            var query = new QueryExpression("flowrun")
            {
                ColumnSet = new ColumnSet("name", "status", "starttime", "endtime", "duration", "errorcode", "errormessage", "workflow", "workflowid"),
                PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 }
            };
            query.Criteria.AddCondition("starttime", ConditionOperator.GreaterEqual, fromUtc);

            var result = new FlowRunQueryResult();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var page = _service.RetrieveMultiple(query);
                foreach (var row in page.Entities)
                {
                    result.Runs.Add(Map(row));
                    if (result.Runs.Count >= maxRows)
                    {
                        result.Truncated = page.MoreRecords || row != page.Entities[page.Entities.Count - 1];
                        return result;
                    }
                }

                if (onPage != null) onPage(result.Runs.Count);
                if (!page.MoreRecords) return result;

                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }

        /// <summary>Organization.flowruntimetoliveinseconds: 0 means FlowRun ingestion is turned off. Null when unreadable.</summary>
        public int? GetRetentionSeconds()
        {
            try
            {
                var query = new QueryExpression("organization") { ColumnSet = new ColumnSet("flowruntimetoliveinseconds"), TopCount = 1 };
                var org = _service.RetrieveMultiple(query).Entities.FirstOrDefault();
                return org != null ? org.GetAttributeValue<int?>("flowruntimetoliveinseconds") : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static RunRecord Map(Entity row)
        {
            var workflow = row.GetAttributeValue<EntityReference>("workflow");
            Guid parsed;
            Guid? workflowId = workflow != null
                ? workflow.Id
                : Guid.TryParse(row.GetAttributeValue<string>("workflowid"), out parsed) ? parsed : (Guid?)null;

            var start = row.GetAttributeValue<DateTime?>("starttime");
            var end = row.GetAttributeValue<DateTime?>("endtime");
            return new RunRecord
            {
                WorkflowId = workflowId,
                RunName = row.GetAttributeValue<string>("name"),
                StartUtc = start.HasValue ? start.Value.ToUniversalTime() : (DateTime?)null,
                EndUtc = end.HasValue ? end.Value.ToUniversalTime() : (DateTime?)null,
                Status = row.GetAttributeValue<string>("status"),
                ErrorCode = row.GetAttributeValue<string>("errorcode"),
                ErrorMessage = row.GetAttributeValue<string>("errormessage"),
                DurationMs = row.GetAttributeValue<long?>("duration")
            };
        }
    }
}
