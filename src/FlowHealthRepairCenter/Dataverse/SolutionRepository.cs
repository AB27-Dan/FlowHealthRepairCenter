using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace FlowHealthRepairCenter.Dataverse
{
    public sealed class SolutionRepository
    {
        /// <summary>System solutions that contain (almost) everything and are useless as a filter or label.</summary>
        internal static readonly HashSet<string> SystemSolutionNames =
            new HashSet<string>(new[] { "Default", "Active", "Basic" }, StringComparer.OrdinalIgnoreCase);

        private readonly IOrganizationService _service;

        public SolutionRepository(IOrganizationService service)
        {
            if (service == null)
            {
                throw new ArgumentNullException("service");
            }

            _service = service;
        }

        public IReadOnlyList<SolutionSummary> GetVisibleSolutions(CancellationToken cancellationToken)
        {
            var query = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "version", "ismanaged")
            };
            query.Criteria.AddCondition("isvisible", ConditionOperator.Equal, true);
            query.AddOrder("friendlyname", OrderType.Ascending);

            return QueryPaging.RetrieveAll(_service, query, cancellationToken)
                .Select(e => new SolutionSummary
                {
                    Id = e.Id,
                    UniqueName = e.GetAttributeValue<string>("uniquename"),
                    FriendlyName = e.GetAttributeValue<string>("friendlyname"),
                    Version = e.GetAttributeValue<string>("version"),
                    IsManaged = e.GetAttributeValue<bool>("ismanaged")
                })
                .Where(s => !SystemSolutionNames.Contains(s.UniqueName ?? string.Empty))
                .ToList();
        }
    }
}
