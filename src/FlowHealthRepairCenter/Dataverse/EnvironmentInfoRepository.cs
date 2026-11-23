using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;

namespace FlowHealthRepairCenter.Dataverse
{
    /// <summary>Who is connected, and to which organization / Power Platform environment.</summary>
    public sealed class EnvironmentIdentity
    {
        public Guid OrganizationId { get; set; }
        public Guid UserId { get; set; }
        public string UserName { get; set; }

        /// <summary>Power Platform environment id, or null when the SDK/organization does not expose it.</summary>
        public string EnvironmentId { get; set; }
    }

    public sealed class EnvironmentInfoRepository
    {
        private readonly IOrganizationService _service;

        public EnvironmentInfoRepository(IOrganizationService service)
        {
            if (service == null) throw new ArgumentNullException("service");
            _service = service;
        }

        public EnvironmentIdentity Get()
        {
            var whoAmI = (WhoAmIResponse)_service.Execute(new WhoAmIRequest());
            var identity = new EnvironmentIdentity
            {
                OrganizationId = whoAmI.OrganizationId,
                UserId = whoAmI.UserId
            };

            try
            {
                var user = _service.Retrieve("systemuser", whoAmI.UserId, new Microsoft.Xrm.Sdk.Query.ColumnSet("fullname", "domainname"));
                identity.UserName = user.GetAttributeValue<string>("domainname") ?? user.GetAttributeValue<string>("fullname");
            }
            catch (Exception)
            {
                // The name is informational only (execution reports); the id is what matters.
            }

            identity.EnvironmentId = TryGetEnvironmentId();
            return identity;
        }

        /// <summary>
        /// Reads OrganizationDetail.EnvironmentId. Accessed by reflection because older SDK builds
        /// do not have the property; in that case the user can enter the id in Settings.
        /// </summary>
        private string TryGetEnvironmentId()
        {
            try
            {
                var response = (RetrieveCurrentOrganizationResponse)_service.Execute(new RetrieveCurrentOrganizationRequest
                {
                    AccessType = EndpointAccessType.Default,
                    Release = OrganizationRelease.Current
                });

                var detail = response.Detail;
                if (detail == null)
                {
                    return null;
                }

                var property = detail.GetType().GetProperty("EnvironmentId");
                var value = property != null ? property.GetValue(detail, null) as string : null;
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
