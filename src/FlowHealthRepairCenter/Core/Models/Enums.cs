namespace FlowHealthRepairCenter.Core.Models
{
    /// <summary>Dataverse workflow.statecode values for modern (category 5) cloud flows.</summary>
    public enum FlowState
    {
        Unknown = -1,
        Off = 0,
        On = 1,
        Suspended = 2
    }

    /// <summary>
    /// Ordered from least to most serious so that "worst finding" can be calculated with Max().
    /// "Unknown" means the tool could not check something; it is never treated as healthy.
    /// </summary>
    public enum Severity
    {
        Info = 0,
        Unknown = 1,
        Warning = 2,
        High = 3,
        Critical = 4
    }

    public enum FindingStatus
    {
        /// <summary>Proven by data the tool read.</summary>
        Confirmed,

        /// <summary>Likely, but could not be fully proven with the data available.</summary>
        Unverified,

        /// <summary>The check could not run (permissions, missing API, parse failure).</summary>
        NotChecked
    }

    public enum ReferenceUsageKind
    {
        /// <summary>The flow binds to a Dataverse connection reference (solution-friendly).</summary>
        ConnectionReference,

        /// <summary>The flow embeds a connection directly (does not move cleanly between environments).</summary>
        EmbeddedConnection,

        /// <summary>The definition entry could not be classified.</summary>
        Unknown
    }
}
