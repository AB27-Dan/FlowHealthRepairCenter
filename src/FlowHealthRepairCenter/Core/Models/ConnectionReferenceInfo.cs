using System;

namespace FlowHealthRepairCenter.Core.Models
{
    /// <summary>A row of the Dataverse connectionreference table, plus the result of its health check.</summary>
    public sealed class ConnectionReferenceInfo
    {
        public ConnectionReferenceInfo()
        {
            HealthState = ConnectionHealthState.NotChecked;
        }

        public Guid Id { get; set; }
        public string LogicalName { get; set; }
        public string DisplayName { get; set; }

        /// <summary>Full connector id, e.g. "/providers/Microsoft.PowerApps/apis/shared_office365".</summary>
        public string ConnectorId { get; set; }

        /// <summary>Bound connection name. Empty means the reference has no connection.</summary>
        public string ConnectionId { get; set; }

        public bool IsActive { get; set; }
        public bool IsManaged { get; set; }
        public DateTime? ModifiedOn { get; set; }

        /// <summary>Dataverse row version, used to detect changes between audit and repair.</summary>
        public string RowVersion { get; set; }

        /// <summary>Result of the management API check of <see cref="ConnectionId"/>.</summary>
        public ConnectionHealthState HealthState { get; set; }

        /// <summary>Status text or error message from the health check. Never contains secrets.</summary>
        public string HealthDetail { get; set; }

        public bool IsBound
        {
            get { return !string.IsNullOrWhiteSpace(ConnectionId); }
        }

        /// <summary>Last segment of <see cref="ConnectorId"/>, comparable with a flow's api name.</summary>
        public string ConnectorName
        {
            get { return GetConnectorName(ConnectorId); }
        }

        public static string GetConnectorName(string connectorId)
        {
            if (string.IsNullOrWhiteSpace(connectorId))
            {
                return null;
            }

            var trimmed = connectorId.Trim().TrimEnd('/');
            var index = trimmed.LastIndexOf('/');
            return index >= 0 ? trimmed.Substring(index + 1) : trimmed;
        }
    }
}
