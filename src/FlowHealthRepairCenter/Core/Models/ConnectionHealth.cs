using System;

namespace FlowHealthRepairCenter.Core.Models
{
    /// <summary>Result of checking a connection through the Power Platform management API.</summary>
    public enum ConnectionHealthState
    {
        /// <summary>No health check ran (not signed in, or the check failed as a whole).</summary>
        NotChecked = 0,

        /// <summary>The API reports the connection as Connected.</summary>
        Connected = 1,

        /// <summary>The API reports an error status (expired credentials, consent missing...).</summary>
        Error = 2,

        /// <summary>Admin scope was used and the connection does not exist in the environment.</summary>
        NotFound = 3,

        /// <summary>User scope was used and the connection is not visible to the signed-in user.</summary>
        NotVisible = 4
    }

    /// <summary>A connection as returned by the Power Apps connections API (no secrets kept).</summary>
    public sealed class ConnectionStatusInfo
    {
        /// <summary>Connection name, the value stored in connectionreference.connectionid.</summary>
        public string ConnectionName { get; set; }

        /// <summary>Connector api name, e.g. "shared_office365".</summary>
        public string ApiName { get; set; }

        public string DisplayName { get; set; }
        public ConnectionHealthState State { get; set; }

        /// <summary>Raw status text from the API ("Connected", "Error", ...).</summary>
        public string StatusText { get; set; }

        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
        public string CreatedBy { get; set; }
        public DateTime? CreatedTime { get; set; }
    }

    /// <summary>One run of a cloud flow from the Power Automate management API.</summary>
    public sealed class FlowRunInfo
    {
        public string RunId { get; set; }
        public string Status { get; set; }
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public string TriggerName { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
    }
}
