using System;
using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Dataverse;
using FlowHealthRepairCenter.Management;
using XrmToolBox.Extensibility;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>Health dashboard: loads run statistics and flow states (read-only).</summary>
    public partial class FlowHealthControl
    {
        private void WireDashboard()
        {
            _dashboard.RefreshRequested += (s, e) =>
            {
                _settings.DashboardPeriodDays = _dashboard.PeriodDays;
                ExecuteMethod(LoadDashboard);
            };
            _dashboard.FlowRequested += (s, id) => ShowFlowFromDashboard(id);
            _dashboard.RunRequested += (s, failure) => OpenRun(failure);
        }

        /// <summary>Scope of the dashboard currently shown (null = all cloud flows).</summary>
        private SolutionSummary _dashboardScope;

        private void LoadDashboard()
        {
            var service = Service;
            if (service == null || _busy)
            {
                return;
            }

            var request = new DashboardRequest
            {
                Solution = _cboSolution.SelectedItem as SolutionSummary,
                PeriodDays = _dashboard.PeriodDays,
                MaxRuns = _settings.DashboardMaxRuns,
                ApiFallback = IsSignedIn() ? new FlowRunClient(PlatformHttp()) : null,
                EnvironmentId = EffectiveEnvironmentId()
            };

            var audit = AuditMatchingScope(request.Solution);
            if (audit != null)
            {
                request.SilentCandidates = audit.Flows
                    .Select(SilentFlowCandidate.From)
                    .Where(c => c != null)
                    .ToList();
            }

            SetBusy(true);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Loading health dashboard (read-only)...",
                IsCancelable = true,
                Work = (worker, args) => RunWithCancellation(worker, args, token =>
                    new DashboardService(service).Load(request, token, (percent, message) => worker.ReportProgress(Math.Max(0, Math.Min(100, percent)), message))),
                ProgressChanged = args =>
                {
                    var message = args.UserState as string;
                    if (!string.IsNullOrEmpty(message)) SetWorkingMessage(message);
                },
                PostWorkCallBack = args =>
                {
                    SetBusy(false);
                    if (args.Cancelled)
                    {
                        SetStatus("Dashboard loading cancelled.");
                        return;
                    }

                    if (args.Error != null)
                    {
                        LogError("Dashboard failed: {0}", args.Error);
                        _dashboard.ShowEmpty("The dashboard could not be loaded: " + args.Error.Message);
                        return;
                    }

                    var data = (DashboardData)args.Result;
                    _dashboardScope = request.Solution;
                    _dashboard.Bind(data);
                    _dashboard.BindAudit(AuditMatchingScope(request.Solution));
                    SetStatus(string.Format(
                        "Dashboard: {0} flows, {1} runs, {2} failed ({3}).",
                        data.FlowsTotal, data.TotalRuns, data.Failed, data.RunSource));
                }
            });
        }

        /// <summary>The last audit, if it covers the same scope as the dashboard.</summary>
        private AuditSnapshot AuditMatchingScope(SolutionSummary solution)
        {
            if (_snapshot == null) return null;
            var scope = solution != null ? solution.UniqueName : null;
            return string.Equals(_snapshot.SolutionUniqueName ?? string.Empty, scope ?? string.Empty, StringComparison.OrdinalIgnoreCase) ? _snapshot : null;
        }

        private void ShowFlowFromDashboard(Guid workflowId)
        {
            if (_snapshot != null && _snapshot.Flows.Any(f => f.WorkflowId == workflowId))
            {
                GoToFlow(workflowId);
                return;
            }

            SetStatus("Run an audit to see definition, connection and finding details for this flow.");
            var environmentId = EffectiveEnvironmentId();
            if (!string.IsNullOrEmpty(environmentId)
                && MessageBox.Show(this, "This flow has not been audited yet. Open it in Power Automate instead?", "Flow", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                OpenUrl(string.Format("https://make.powerautomate.com/environments/{0}/flows/{1}/details", Uri.EscapeDataString(environmentId), workflowId.ToString("D")));
            }
        }

        private void OpenRun(RunFailure failure)
        {
            var environmentId = EffectiveEnvironmentId();
            if (failure == null || !failure.WorkflowId.HasValue)
            {
                return;
            }

            if (string.IsNullOrEmpty(environmentId))
            {
                MessageBox.Show(this, "The environment id is unknown, so the run cannot be opened. Set it in Settings.", "Open run", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var url = string.IsNullOrEmpty(failure.RunName)
                ? string.Format("https://make.powerautomate.com/environments/{0}/flows/{1}/details", Uri.EscapeDataString(environmentId), failure.WorkflowId.Value.ToString("D"))
                : string.Format("https://make.powerautomate.com/environments/{0}/flows/{1}/runs/{2}", Uri.EscapeDataString(environmentId), failure.WorkflowId.Value.ToString("D"), Uri.EscapeDataString(failure.RunName));
            OpenUrl(url);
        }

        private void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not open the browser: " + ex.Message + Environment.NewLine + url, "Open", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
