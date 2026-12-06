using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using FlowHealthRepairCenter.Core.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;

namespace FlowHealthRepairCenter.Dataverse
{
    /// <summary>Counts rows created (or changed) in a table since a point in time. Read-only.</summary>
    public sealed class TableActivityCounter
    {
        /// <summary>Dataverse refuses aggregate queries over this many rows.</summary>
        public const int AggregateLimit = 50000;

        private static readonly Regex LogicalName = new Regex("^[a-z0-9_]{1,128}$", RegexOptions.Compiled);

        private readonly IOrganizationService _service;
        private readonly Dictionary<string, string> _primaryIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public TableActivityCounter(IOrganizationService service)
        {
            if (service == null) throw new ArgumentNullException("service");
            _service = service;
        }

        /// <summary>Null when the table can't be counted (unknown table, no read access).</summary>
        public TableRowCount Count(string table, bool includeChanges, DateTime sinceUtc)
        {
            if (string.IsNullOrWhiteSpace(table) || !LogicalName.IsMatch(table.Trim().ToLowerInvariant()))
            {
                return null;
            }

            table = table.Trim().ToLowerInvariant();
            try
            {
                var primaryId = PrimaryId(table);
                var fetch = string.Format(
                    CultureInfo.InvariantCulture,
                    "<fetch aggregate='true'><entity name='{0}'><attribute name='{1}' alias='rows' aggregate='count' />" +
                    "<filter><condition attribute='{2}' operator='ge' value='{3}' /></filter></entity></fetch>",
                    table, primaryId, includeChanges ? "modifiedon" : "createdon",
                    DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));

                var result = _service.RetrieveMultiple(new FetchExpression(fetch));
                if (result.Entities.Count == 0)
                {
                    return new TableRowCount { Rows = 0 };
                }

                var aliased = result.Entities[0].GetAttributeValue<AliasedValue>("rows");
                var value = aliased != null ? aliased.Value : null;
                return new TableRowCount { Rows = value is int ? (int)value : value is long ? (long)value : 0 };
            }
            catch (Exception ex)
            {
                if (ex.Message.IndexOf("AggregateQueryRecordLimit", StringComparison.OrdinalIgnoreCase) >= 0
                    || ex.Message.IndexOf("maximum record limit", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new TableRowCount { Rows = AggregateLimit, AtLeast = true };
                }

                return null;
            }
        }

        private string PrimaryId(string table)
        {
            string primaryId;
            if (_primaryIds.TryGetValue(table, out primaryId))
            {
                return primaryId;
            }

            var response = (RetrieveEntityResponse)_service.Execute(new RetrieveEntityRequest
            {
                LogicalName = table,
                EntityFilters = EntityFilters.Entity
            });
            primaryId = response.EntityMetadata.PrimaryIdAttribute;
            _primaryIds[table] = primaryId;
            return primaryId;
        }
    }
}
