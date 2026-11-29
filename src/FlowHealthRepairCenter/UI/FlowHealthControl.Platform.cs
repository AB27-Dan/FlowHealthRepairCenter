using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Management;
using XrmToolBox.Extensibility;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>Power Platform sign-in, connection health source, run history and settings.</summary>
    public partial class FlowHealthControl
    {
        private DeviceCodeAuthenticator _auth;
        private PowerPlatformHttpClient _platformHttp;
        private DeviceCodeDialog _deviceCodeDialog;

        private bool IsSignedIn()
        {
            return _auth != null && _auth.IsSignedIn;
        }

        private IConnectionHealthSource CreateHealthSource()
        {
            return IsSignedIn() ? new ConnectionHealthClient(PlatformHttp()) : null;
        }

        private PowerPlatformHttpClient PlatformHttp()
        {
            if (_platformHttp == null)
            {
                _platformHttp = new PowerPlatformHttpClient(_auth);
            }
            return _platformHttp;
        }

        private void SignInPlatform()
        {
            if (_busy)
            {
                return;
            }

            DeviceCodeAuthenticator auth;
            try
            {
                DisposePlatform();
                auth = new DeviceCodeAuthenticator(_settings.ClientId, _settings.Tenant);
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(this, ex.Message, "Sign in", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SetBusy(true);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Waiting for Power Platform sign-in...",
                IsCancelable = true,
                Work = (worker, args) =>
                {
                    RunWithCancellation(worker, args, token =>
                    {
                        auth.SignIn(ConnectionHealthClient.Resource, info => worker.ReportProgress(0, info), token);
                        return auth;
                    });
                },
                ProgressChanged = args =>
                {
                    var info = args.UserState as DeviceCodeInfo;
                    if (info == null)
                    {
                        return;
                    }

                    SetWorkingMessage("Enter code " + info.UserCode + " at " + info.VerificationUri);
                    CloseDeviceCodeDialog();
                    _deviceCodeDialog = new DeviceCodeDialog(info);
                    _deviceCodeDialog.Show(this);
                },
                PostWorkCallBack = args =>
                {
                    CloseDeviceCodeDialog();
                    SetBusy(false);

                    if (args.Cancelled)
                    {
                        auth.Dispose();
                        SetStatus("Sign-in cancelled.");
                        return;
                    }

                    if (args.Error != null)
                    {
                        auth.Dispose();
                        LogError("Power Platform sign-in failed: {0}", args.Error.Message);
                        MessageBox.Show(this, args.Error.Message, "Sign in failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        UpdatePlatformLabel();
                        return;
                    }

                    _auth = auth;
                    UpdatePlatformLabel();
                    UpdateCommandState();
                    SetStatus("Signed in to Power Platform. Run the audit again to check connection health.");
                }
            });
        }

        private void SignOutPlatform(bool silent)
        {
            var wasSignedIn = IsSignedIn();
            DisposePlatform();
            _knownConnections = new List<ConnectionStatusInfo>();
            UpdatePlatformLabel();
            UpdateCommandState();

            if (!silent && wasSignedIn)
            {
                SetStatus("Signed out of Power Platform. Tokens were discarded.");
            }
        }

        private void DisposePlatform()
        {
            if (_platformHttp != null)
            {
                _platformHttp.Dispose();
                _platformHttp = null;
            }

            if (_auth != null)
            {
                _auth.Dispose();
                _auth = null;
            }
        }

        private void CloseDeviceCodeDialog()
        {
            if (_deviceCodeDialog != null)
            {
                _deviceCodeDialog.Close();
                _deviceCodeDialog.Dispose();
                _deviceCodeDialog = null;
            }
        }

        private void UpdatePlatformLabel()
        {
            if (_lblPlatform == null)
            {
                return;
            }

            if (IsSignedIn())
            {
                _lblPlatform.Text = string.Format(
                    "Power Platform: {0}{1}",
                    string.IsNullOrEmpty(_auth.Account) ? "signed in" : _auth.Account,
                    _settings.UseAdminScope ? " (admin scope)" : " (user scope)");
            }
            else
            {
                _lblPlatform.Text = "Power Platform: not signed in (connection health not checked)";
            }

            _miSignIn.Enabled = !IsSignedIn();
            _miSignOut.Enabled = IsSignedIn();
        }

        private void LoadRunHistory()
        {
            var flow = SelectedFlow();
            var environmentId = EffectiveEnvironmentId();
            if (flow == null || _busy)
            {
                return;
            }

            if (!IsSignedIn())
            {
                MessageBox.Show(this, "Sign in to Power Platform first (toolbar: Power Platform > Sign in).", "Run history", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (string.IsNullOrEmpty(environmentId))
            {
                MessageBox.Show(this, "The environment id is unknown. Set it in Settings.", "Run history", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var client = new FlowRunClient(PlatformHttp());
            var top = _settings.RunHistoryCount;
            var workflowId = flow.WorkflowId;

            SetBusy(true);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Loading run history...",
                IsCancelable = true,
                Work = (worker, args) => RunWithCancellation(worker, args, token => client.GetRecentRuns(environmentId, workflowId, top, token)),
                PostWorkCallBack = args =>
                {
                    SetBusy(false);
                    if (args.Cancelled)
                    {
                        return;
                    }

                    if (args.Error != null)
                    {
                        _lblRuns.Text = "Could not load runs: " + args.Error.Message;
                        LogWarning("Run history failed: {0}", args.Error.Message);
                        return;
                    }

                    // Ignore the result if the user selected another flow meanwhile.
                    var current = SelectedFlow();
                    if (current == null || current.WorkflowId != workflowId)
                    {
                        return;
                    }

                    var runs = (IReadOnlyList<FlowRunInfo>)args.Result;
                    _gridRuns.DataSource = new SortableBindingList<RunRow>(runs.Select(r => new RunRow
                    {
                        Status = r.Status,
                        Started = r.StartTime.HasValue ? r.StartTime.Value.ToLocalTime() : (DateTime?)null,
                        DurationSeconds = r.StartTime.HasValue && r.EndTime.HasValue ? Math.Round((r.EndTime.Value - r.StartTime.Value).TotalSeconds, 1) : (double?)null,
                        Trigger = r.TriggerName,
                        Error = string.IsNullOrEmpty(r.ErrorCode) ? r.ErrorMessage : r.ErrorCode + ": " + r.ErrorMessage,
                        RunId = r.RunId
                    }));
                    Weights(_gridRuns, new Dictionary<string, float>
                    {
                        { "Status", 10 }, { "Started", 16 }, { "DurationSeconds", 9 }, { "Trigger", 18 }, { "Error", 35 }, { "RunId", 12 }
                    });

                    var failed = runs.Count(r => string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase));
                    _lblRuns.Text = string.Format("{0} runs, {1} failed", runs.Count, failed);
                }
            });
        }

        private void OpenSelectedFlow()
        {
            var flow = SelectedFlow();
            var environmentId = EffectiveEnvironmentId();
            if (flow == null || string.IsNullOrEmpty(environmentId))
            {
                return;
            }

            var url = string.Format(
                "https://make.powerautomate.com/environments/{0}/flows/{1}/details",
                Uri.EscapeDataString(environmentId),
                flow.WorkflowId.ToString("D"));

            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not open the browser: " + ex.Message + Environment.NewLine + url, "Open flow", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void LoadSettings()
        {
            PluginSettings loaded;
            try
            {
                if (SettingsManager.Instance.TryLoad(GetType(), out loaded) && loaded != null)
                {
                    _settings = loaded;
                }
            }
            catch (Exception ex)
            {
                LogWarning("Settings could not be loaded, using defaults: {0}", ex.Message);
            }

            if (string.IsNullOrWhiteSpace(_settings.ClientId)) _settings.ClientId = PluginSettings.DefaultClientId;
            if (string.IsNullOrWhiteSpace(_settings.Tenant)) _settings.Tenant = "organizations";
            if (_settings.RunHistoryCount < 1 || _settings.RunHistoryCount > 50) _settings.RunHistoryCount = 25;
            LoadSettingsDefaults();
        }

        private void SaveSettings()
        {
            try
            {
                SettingsManager.Instance.Save(GetType(), _settings);
            }
            catch (Exception ex)
            {
                LogWarning("Settings could not be saved: {0}", ex.Message);
            }
        }

        private void EditSettings()
        {
            var copy = new PluginSettings
            {
                ClientId = _settings.ClientId,
                Tenant = _settings.Tenant,
                UseAdminScope = _settings.UseAdminScope,
                EnvironmentIdOverride = _settings.EnvironmentIdOverride,
                RunHistoryCount = _settings.RunHistoryCount,
                LastSolutionUniqueName = _settings.LastSolutionUniqueName,
                LoadDashboardOnConnect = _settings.LoadDashboardOnConnect,
                DashboardPeriodDays = _settings.DashboardPeriodDays,
                DashboardMaxRuns = _settings.DashboardMaxRuns
            };

            using (var dialog = new SettingsDialog(copy))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
            }

            var signInChanged = !string.Equals(copy.ClientId, _settings.ClientId, StringComparison.OrdinalIgnoreCase)
                                || !string.Equals(copy.Tenant, _settings.Tenant, StringComparison.OrdinalIgnoreCase);

            _settings = copy;
            LoadSettingsDefaults();
            SaveSettings();

            if (signInChanged && IsSignedIn())
            {
                SignOutPlatform(silent: false);
                SetStatus("Sign-in settings changed: signed out. Sign in again.");
            }

            UpdateEnvironmentLabel();
            UpdatePlatformLabel();
            UpdateCommandState();
        }

        private void LoadSettingsDefaults()
        {
            if (_settings.DashboardMaxRuns < 1000) _settings.DashboardMaxRuns = 50000;
            if (new[] { 1, 7, 14, 28 }.All(d => d != _settings.DashboardPeriodDays)) _settings.DashboardPeriodDays = 7;
            _dashboard.PeriodDays = _settings.DashboardPeriodDays;
            if (string.IsNullOrWhiteSpace(_settings.ClientId)) _settings.ClientId = PluginSettings.DefaultClientId;
            if (string.IsNullOrWhiteSpace(_settings.Tenant)) _settings.Tenant = "organizations";
            if (_settings.RunHistoryCount < 1 || _settings.RunHistoryCount > 50) _settings.RunHistoryCount = 25;
        }
    }
}
