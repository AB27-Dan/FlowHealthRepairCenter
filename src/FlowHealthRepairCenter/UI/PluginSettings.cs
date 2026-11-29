using System.ComponentModel;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>
    /// Saved with XrmToolBox's SettingsManager (per Windows user). Edited in a PropertyGrid.
    /// Deliberately contains no tokens, secrets or repair options that weaken safety checks.
    /// </summary>
    public sealed class PluginSettings
    {
        /// <summary>
        /// Public client id used for the device code sign-in. The default is the well-known
        /// Microsoft Azure PowerShell public client, which is also what the Power Apps admin
        /// PowerShell module uses; organisations that block it can register their own app.
        /// </summary>
        public const string DefaultClientId = "1950a258-227b-4e31-a9cf-717495945fc2";

        public PluginSettings()
        {
            ClientId = DefaultClientId;
            Tenant = "organizations";
            RunHistoryCount = 25;
            LoadDashboardOnConnect = true;
            DashboardPeriodDays = 7;
            DashboardMaxRuns = 50000;
        }

        [Category("Dashboard")]
        [DisplayName("Load dashboard on connect")]
        [Description("Load the health dashboard automatically when the tool connects to an environment. It is read-only.")]
        public bool LoadDashboardOnConnect { get; set; }

        [Category("Dashboard")]
        [DisplayName("Default period (days)")]
        [Description("1, 7, 14 or 28.")]
        public int DashboardPeriodDays { get; set; }

        [Category("Dashboard")]
        [DisplayName("Maximum runs to read")]
        [Description("Upper limit of FlowRun rows read for the dashboard (keeps busy environments fast). Counts are marked as a lower bound when reached.")]
        public int DashboardMaxRuns { get; set; }

        [Category("Power Platform sign-in")]
        [DisplayName("Client (application) id")]
        [Description("Public client app used for device code sign-in. Register your own app (public client flows enabled, delegated PowerApps Service and Power Automate permissions) if your tenant blocks the default.")]
        public string ClientId { get; set; }

        [Category("Power Platform sign-in")]
        [DisplayName("Tenant")]
        [Description("Tenant id or domain, or 'organizations' for any work account.")]
        public string Tenant { get; set; }

        [Category("Connection health")]
        [DisplayName("Use admin scope")]
        [Description("List every connection in the environment (needs Power Platform administrator or environment admin). Off: only connections visible to the signed-in user are checked; the rest are reported as 'not visible'.")]
        public bool UseAdminScope { get; set; }

        [Category("Connection health")]
        [DisplayName("Environment id override")]
        [Description("Power Platform environment id. Leave empty to read it from Dataverse automatically.")]
        public string EnvironmentIdOverride { get; set; }

        [Category("Run history")]
        [DisplayName("Runs to load")]
        [Description("How many recent runs to load for the selected flow (1-50).")]
        public int RunHistoryCount { get; set; }

        [Browsable(false)]
        public string LastSolutionUniqueName { get; set; }
    }
}
