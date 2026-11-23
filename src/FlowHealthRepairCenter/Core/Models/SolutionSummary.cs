using System;

namespace FlowHealthRepairCenter.Core.Models
{
    public sealed class SolutionSummary
    {
        public Guid Id { get; set; }
        public string UniqueName { get; set; }
        public string FriendlyName { get; set; }
        public string Version { get; set; }
        public bool IsManaged { get; set; }

        /// <summary>Used by the solution drop-down.</summary>
        public override string ToString()
        {
            return string.Format(
                "{0} ({1}, {2})",
                string.IsNullOrWhiteSpace(FriendlyName) ? UniqueName : FriendlyName,
                Version,
                IsManaged ? "managed" : "unmanaged");
        }
    }
}
