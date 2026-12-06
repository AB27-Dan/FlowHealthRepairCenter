using System;
using System.Collections.Generic;

namespace FlowHealthRepairCenter.Core.Models
{
    /// <summary>
    /// The Dataverse trigger of a flow ("When a row is added, modified or deleted"), read from the
    /// flow definition. Dataverse stores a matching <see cref="TriggerRegistrationInfo"/> for it.
    /// </summary>
    public sealed class DataverseTriggerInfo
    {
        public string TriggerName { get; set; }

        /// <summary>Logical name of the table the trigger watches (for example "annotation").</summary>
        public string TableName { get; set; }

        /// <summary>1 Create, 2 Delete, 3 Update, 4 Create or Update, 5 Create or Delete, 6 Update or Delete, 7 all.</summary>
        public int? Message { get; set; }

        /// <summary>1 User, 2 Business unit, 3 Parent/child business units, 4 Organization.</summary>
        public int? Scope { get; set; }

        public string FilteringAttributes { get; set; }
        public string FilterExpression { get; set; }

        /// <summary>True when the trigger fires for new rows.</summary>
        public bool FiresOnCreate
        {
            get { return Message == 1 || Message == 4 || Message == 5 || Message == 7; }
        }

        /// <summary>True when the trigger fires for changed rows.</summary>
        public bool FiresOnUpdate
        {
            get { return Message == 3 || Message == 4 || Message == 6 || Message == 7; }
        }

        public static string MessageName(int? message)
        {
            switch (message)
            {
                case 1: return "Added";
                case 2: return "Deleted";
                case 3: return "Modified";
                case 4: return "Added or modified";
                case 5: return "Added or deleted";
                case 6: return "Modified or deleted";
                case 7: return "Added, modified or deleted";
                default: return message.HasValue ? "Event " + message.Value : null;
            }
        }

        public static string ScopeName(int? scope)
        {
            switch (scope)
            {
                case 1: return "User";
                case 2: return "Business unit";
                case 3: return "Parent: child business units";
                case 4: return "Organization";
                default: return scope.HasValue ? "Scope " + scope.Value : null;
            }
        }
    }

    /// <summary>
    /// A Dataverse trigger registration (callbackregistration row). Dataverse creates one when a flow
    /// with a Dataverse trigger is turned on; it is owned by the user who turned the flow on, which
    /// can differ from the flow owner. Never holds the callback URL.
    /// </summary>
    public sealed class TriggerRegistrationInfo
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string EntityName { get; set; }
        public string SdkMessageName { get; set; }
        public int? Scope { get; set; }
        public string FilterExpression { get; set; }
        public string FilteringAttributes { get; set; }
        public DateTime? CreatedOn { get; set; }
        public DateTime? ModifiedOn { get; set; }

        public Guid? OwnerId { get; set; }
        public string OwnerName { get; set; }
        public bool? OwnerIsDisabled { get; set; }
        public bool? OwnerIsLicensed { get; set; }

        /// <summary>systemuser.accessmode: 0 Read-Write, 1 Administrative, 2 Read, 3 Support user, 4 Non-interactive, 5 Delegated admin.</summary>
        public int? OwnerAccessMode { get; set; }

        public bool OwnerIsApplicationUser { get; set; }

        /// <summary>Flow id taken from the registration name ("&lt;flow id&gt;:..."); null for older name formats.</summary>
        public Guid? WorkflowId { get; set; }

        /// <summary>Name of the flow when it is in the audited scope.</summary>
        public string FlowName { get; set; }

        /// <summary>
        /// Owner is enabled but can't be relied on to deliver events: unlicensed, or a special access
        /// mode (Administrative, Support user, Delegated admin). Application and non-interactive users
        /// are not counted: they are normally unlicensed by design.
        /// </summary>
        public bool OwnerIsUnlicensedOrAdministrative
        {
            get
            {
                if (OwnerIsDisabled == true || OwnerIsApplicationUser || OwnerAccessMode == 4)
                {
                    return false;
                }

                return OwnerIsLicensed == false || OwnerAccessMode == 1 || OwnerAccessMode == 3 || OwnerAccessMode == 5;
            }
        }

        public string OwnerState
        {
            get
            {
                if (OwnerIsDisabled == true) return "Disabled";
                if (OwnerIsApplicationUser) return "Application user";
                if (OwnerAccessMode == 4) return "Non-interactive";
                var parts = new List<string>();
                if (OwnerIsLicensed == false) parts.Add("Not licensed");
                var mode = AccessModeName(OwnerAccessMode);
                if (OwnerAccessMode.HasValue && OwnerAccessMode != 0) parts.Add(mode);
                if (parts.Count > 0) return string.Join(", ", parts);
                return OwnerIsDisabled == false ? "OK" : "Unknown";
            }
        }

        public static string AccessModeName(int? accessMode)
        {
            switch (accessMode)
            {
                case 0: return "Read-Write";
                case 1: return "Administrative";
                case 2: return "Read";
                case 3: return "Support user";
                case 4: return "Non-interactive";
                case 5: return "Delegated admin";
                default: return accessMode.HasValue ? "Access mode " + accessMode.Value : null;
            }
        }

        /// <summary>Newer Dataverse triggers name the registration "&lt;flow id&gt;:&lt;suffix&gt;".</summary>
        public static Guid? ParseFlowId(string registrationName)
        {
            if (string.IsNullOrWhiteSpace(registrationName))
            {
                return null;
            }

            var name = registrationName.Trim();
            var colon = name.IndexOf(':');
            var prefix = colon >= 0 ? name.Substring(0, colon) : name;
            Guid id;
            return Guid.TryParse(prefix, out id) ? id : (Guid?)null;
        }
    }
}
