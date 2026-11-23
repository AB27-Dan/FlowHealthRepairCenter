using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace FlowHealthRepairCenter.Dataverse
{
    internal static class QueryPaging
    {
        /// <summary>
        /// Retrieves every page of a QueryExpression using paging cookies.
        /// Checks for cancellation between pages (never in the middle of a request).
        /// </summary>
        public static List<Entity> RetrieveAll(
            IOrganizationService service,
            QueryExpression query,
            CancellationToken cancellationToken,
            Action<int> onPageLoaded = null,
            int pageSize = 5000)
        {
            if (service == null)
            {
                throw new ArgumentNullException("service");
            }

            var results = new List<Entity>();
            query.PageInfo = new PagingInfo { Count = pageSize, PageNumber = 1, PagingCookie = null };

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var page = service.RetrieveMultiple(query);
                results.AddRange(page.Entities);

                if (onPageLoaded != null)
                {
                    onPageLoaded(results.Count);
                }

                if (!page.MoreRecords)
                {
                    break;
                }

                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            return results;
        }

        public static T GetAliased<T>(Entity entity, string alias, string attribute)
        {
            object raw;
            if (!entity.Attributes.TryGetValue(alias + "." + attribute, out raw))
            {
                return default(T);
            }

            var aliased = raw as AliasedValue;
            var value = aliased != null ? aliased.Value : raw;
            return value is T ? (T)value : default(T);
        }

        public static int? GetOptionValue(Entity entity, string attribute)
        {
            var option = entity.GetAttributeValue<OptionSetValue>(attribute);
            return option != null ? option.Value : (int?)null;
        }
    }
}
