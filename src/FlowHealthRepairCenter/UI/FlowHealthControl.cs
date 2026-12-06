using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Compare;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;
using FlowHealthRepairCenter.Dataverse;
using FlowHealthRepairCenter.Management;
using McTools.Xrm.Connection;
using Microsoft.Xrm.Sdk;
using XrmToolBox.Extensibility;
using XrmToolBox.Extensibility.Interfaces;
using Label = System.Windows.Forms.Label;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>
    /// Main screen. The layout is built in code (FlowHealthControl.Layout.cs) so it stays readable
    /// in source control. All Dataverse and API calls run in XrmToolBox background workers.
    /// Only the repair partial (FlowHealthControl.Repair.cs) can write, and only in repair mode,
    /// after preflight and explicit approval.
    /// </summary>
    public partial class FlowHealthControl : PluginControlBase, IHelpPlugin
    {
        /// <summary>Publisher website, used by the XrmToolBox Help menu and the "by 365solution" link.</summary>
        internal const string PublisherUrl = "https://www.365solution.dk/";
        internal const string PublisherName = "365solution";
        internal const string PublisherSite = "www.365solution.dk";
        internal const string AuthorName = "Abhishek Bhansali";

        /// <summary>IHelpPlugin: opened by XrmToolBox's Help menu for this tool.</summary>
        public string HelpUrl
        {
            get { return PublisherUrl; }
        }

        private const string AllFlowsItem = "(All cloud flows in the environment)";

        // Toolbar
        private ToolStrip _toolStrip;
        private ToolStripButton _btnClose;
        private ToolStripComboBox _cboSolution;
        private ToolStripButton _btnLoadSolutions;
        private ToolStripButton _btnRunAudit;
        private ToolStripTextBox _txtSearch;
        private ToolStripComboBox _cboSeverity;
        private ToolStripButton _btnIssuesOnly;
        private ToolStripDropDownButton _btnExport;
        private ToolStripDropDownButton _btnSignIn;
        private ToolStripMenuItem _miSignIn;
        private ToolStripMenuItem _miSignOut;
        private ToolStripButton _btnRepairMode;
        private ToolStripButton _btnSettings;

        // Header
        private Label _lblEnvironment;
        private Label _lblModeBadge;
        private Label _lblPlatform;
        private Label _mFlows;
        private Label _mFlowsWithIssues;
        private Label _mCritical;
        private Label _mHigh;
        private Label _mWarning;
        private Label _mReferences;

        // Tabs
        private TabControl _tabs;
        private TabPage _tabDashboard;
        private TabPage _tabBulk;
        private DashboardView _dashboard;
        private TabPage _tabFlows;
        private TabPage _tabReferences;
        private TabPage _tabFindings;
        private TabPage _tabRepair;
        private TabPage _tabExecutions;
        private TabPage _tabCompare;

        // Flows tab
        private ToolStripButton _btnPlanTurnOn;
        private ToolStripButton _btnPlanTurnOff;
        private ToolStripButton _btnOpenFlow;
        private SplitContainer _flowSplit;
        private SplitContainer _detailSplit;
        private DataGridView _gridFlows;
        private DataGridView _gridFlowConnectors;
        private RichTextBox _txtDetails;
        private ToolStripButton _btnLoadRuns;
        private ToolStripLabel _lblRuns;
        private DataGridView _gridRuns;

        // References tab
        private ToolStripButton _btnPlanRebind;
        private DataGridView _gridReferences;

        // Findings tab
        private DataGridView _gridFindings;

        // Repair tab
        private ToolStripButton _btnPreflight;
        private ToolStripButton _btnExecute;
        private ToolStripButton _btnRemoveItem;
        private ToolStripButton _btnClearPlan;
        private ToolStripButton _btnExportPlan;
        private ToolStripButton _btnAllowUnverified;
        private ToolStripLabel _lblPlanSummary;
        private DataGridView _gridPlan;
        private RichTextBox _txtPlanDetails;

        // Executions tab
        private ToolStripComboBox _cboExecutions;
        private ToolStripButton _btnExportExecJson;
        private ToolStripButton _btnExportExecCsv;
        private ToolStripButton _btnRollback;
        private DataGridView _gridExecution;

        // Compare tab
        private ToolStripButton _btnLoadBaseline;
        private ToolStripButton _btnExportDiff;
        private ToolStripLabel _lblBaseline;
        private DataGridView _gridDifferences;

        // Status
        private ToolStripStatusLabel _lblStatus;

        // State
        private readonly System.Windows.Forms.Timer _searchDebounce = new System.Windows.Forms.Timer { Interval = 250 };
        private readonly Dictionary<string, Font> _detailFonts = new Dictionary<string, Font>();
        private PluginSettings _settings = new PluginSettings();
        private EnvironmentIdentity _identity;
        private AuditSnapshot _snapshot;
        private Dictionary<Guid, List<AuditFinding>> _findingsByFlow = new Dictionary<Guid, List<AuditFinding>>();
        private IReadOnlyList<ConnectionStatusInfo> _knownConnections = new List<ConnectionStatusInfo>();
        private bool _busy;

        public FlowHealthControl()
        {
            AutoScaleMode = AutoScaleMode.Font;
            Font = SystemFonts.MessageBoxFont;
            BuildLayout();
            WireEvents();
            LoadSettings();
            UpdateEnvironmentLabel();
            UpdatePlatformLabel();
            UpdateModeBadge();
            UpdateCommandState();
        }

        #region XrmToolBox lifecycle

        public override void UpdateConnection(IOrganizationService newService, ConnectionDetail detail, string actionName, object parameter)
        {
            base.UpdateConnection(newService, detail, actionName, parameter);

            // Everything belongs to one environment: never show or reuse it against another one.
            ClearSnapshot();
            ClearRepairState();
            ClearComparison();
            ClearBulk();
            _dashboard.ShowEmpty(newService == null ? "Connect to an environment to see the health dashboard." : "Loading...");
            _dashboard.BindAudit(null);
            _identity = null;
            SignOutPlatform(silent: true);

            UpdateEnvironmentLabel();
            UpdateCommandState();

            if (newService != null)
            {
                LoadEnvironment();
            }
        }

        public override void ClosingPlugin(PluginCloseInfo info)
        {
            SaveSettings();
            DisposePlatform();
            base.ClosingPlugin(info);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // SplitterDistance throws if the container is still smaller than the value, so set it only
            // once the control has its real size, and keep the WinForms default otherwise.
            TrySetSplitter(_flowSplit, 0.6);
            TrySetSplitter(_detailSplit, 0.35);
        }

        #endregion

        #region Environment and audit

        private void LoadEnvironment()
        {
            var service = Service;
            if (service == null || _busy)
            {
                return;
            }

            SetBusy(true);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Reading environment and solutions...",
                Work = (worker, args) =>
                {
                    var identity = new EnvironmentInfoRepository(service).Get();
                    var solutions = new SolutionRepository(service).GetVisibleSolutions(CancellationToken.None);
                    args.Result = Tuple.Create(identity, solutions);
                },
                PostWorkCallBack = args =>
                {
                    SetBusy(false);
                    if (args.Error != null)
                    {
                        LogError("Loading environment failed: {0}", args.Error);
                        SetStatus("Could not read the environment: " + args.Error.Message);
                        return;
                    }

                    var result = (Tuple<EnvironmentIdentity, IReadOnlyList<SolutionSummary>>)args.Result;
                    _identity = result.Item1;
                    BindSolutions(result.Item2);
                    UpdateEnvironmentLabel();
                    UpdatePlatformLabel();
                    SetStatus(string.Format("{0} solutions loaded. Choose a scope and click Run audit.", result.Item2.Count));

                    if (_settings.LoadDashboardOnConnect)
                    {
                        LoadDashboard();
                    }
                }
            });
        }

        private void BindSolutions(IReadOnlyList<SolutionSummary> solutions)
        {
            var previous = _cboSolution.SelectedItem as SolutionSummary;
            var previousName = previous != null ? previous.UniqueName : _settings.LastSolutionUniqueName;

            _cboSolution.BeginUpdate();
            _cboSolution.Items.Clear();
            _cboSolution.Items.Add(AllFlowsItem);
            foreach (var solution in solutions)
            {
                _cboSolution.Items.Add(solution);
            }
            _cboSolution.EndUpdate();
            BindBulkSolutions(solutions);

            var restore = string.IsNullOrEmpty(previousName)
                ? null
                : solutions.FirstOrDefault(s => string.Equals(s.UniqueName, previousName, StringComparison.OrdinalIgnoreCase));
            _cboSolution.SelectedItem = (object)restore ?? AllFlowsItem;
        }

        private sealed class AuditWorkResult
        {
            public EnvironmentIdentity Identity { get; set; }
            public AuditSnapshot Snapshot { get; set; }
            public IReadOnlyList<ConnectionStatusInfo> Connections { get; set; }
        }

        private void RunAudit()
        {
            var service = Service;
            if (service == null || _busy)
            {
                return;
            }

            var solution = _cboSolution.SelectedItem as SolutionSummary;
            _settings.LastSolutionUniqueName = solution != null ? solution.UniqueName : null;

            var healthSource = CreateHealthSource();
            var adminScope = _settings.UseAdminScope;
            var environmentName = EnvironmentDisplayName();
            var environmentUrl = ConnectionDetail != null ? ConnectionDetail.WebApplicationUrl : null;
            var environmentIdOverride = _settings.EnvironmentIdOverride;

            SetBusy(true);
            SetStatus("Running audit (read-only)...");

            WorkAsync(new WorkAsyncInfo
            {
                Message = "Running audit (read-only)...",
                IsCancelable = true,
                Work = (worker, args) =>
                {
                    RunWithCancellation(worker, args, token =>
                    {
                        var identity = new EnvironmentInfoRepository(service).Get();
                        var request = new AuditRequest
                        {
                            EnvironmentName = environmentName,
                            EnvironmentUrl = environmentUrl,
                            OrganizationId = identity.OrganizationId,
                            EnvironmentId = !string.IsNullOrWhiteSpace(environmentIdOverride) ? environmentIdOverride.Trim() : identity.EnvironmentId,
                            Solution = solution,
                            HealthSource = healthSource,
                            AdminScope = adminScope
                        };

                        var snapshot = new FlowAuditService(service).Run(
                            request,
                            token,
                            (percent, message) => worker.ReportProgress(Math.Max(0, Math.Min(100, percent)), message));

                        return new AuditWorkResult
                        {
                            Identity = identity,
                            Snapshot = snapshot,
                            Connections = request.RetrievedConnections ?? new List<ConnectionStatusInfo>()
                        };
                    });
                },
                ProgressChanged = args =>
                {
                    var message = args.UserState as string;
                    if (!string.IsNullOrEmpty(message))
                    {
                        SetWorkingMessage(message);
                    }
                },
                PostWorkCallBack = args =>
                {
                    SetBusy(false);

                    if (args.Cancelled)
                    {
                        SetStatus("Audit cancelled. Nothing was changed in the environment.");
                        return;
                    }

                    if (args.Error != null)
                    {
                        LogError("Audit failed: {0}", args.Error);
                        SetStatus("Audit failed: " + args.Error.Message);
                        MessageBox.Show(this, args.Error.Message, "Audit failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    var result = (AuditWorkResult)args.Result;
                    _identity = result.Identity;
                    _snapshot = result.Snapshot;
                    _knownConnections = result.Connections;
                    LogInfo("Audit {0} completed: {1} flows, {2} findings. {3}", _snapshot.SnapshotId, _snapshot.Flows.Count, _snapshot.Findings.Count, _snapshot.ConnectionHealthNote);

                    OnNewSnapshot();
                    BindSnapshot();
                    RefreshComparison();
                    _dashboard.BindAudit(AuditMatchingScope(_dashboardScope));
                }
            });
        }

        /// <summary>
        /// Bridges XrmToolBox's BackgroundWorker cancel button to a CancellationToken and maps
        /// OperationCanceledException to a cancelled result.
        /// </summary>
        private static void RunWithCancellation(System.ComponentModel.BackgroundWorker worker, System.ComponentModel.DoWorkEventArgs args, Func<CancellationToken, object> work)
        {
            using (var cts = new CancellationTokenSource())
            using (new System.Threading.Timer(
                _ =>
                {
                    try
                    {
                        if (worker.CancellationPending)
                        {
                            cts.Cancel();
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                        // Work already finished.
                    }
                },
                null, 200, 200))
            {
                try
                {
                    args.Result = work(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    args.Cancel = true;
                }
            }
        }

        #endregion

        #region Binding

        private void BindSnapshot()
        {
            _findingsByFlow = _snapshot.Findings
                .Where(f => f.WorkflowId.HasValue)
                .GroupBy(f => f.WorkflowId.Value)
                .ToDictionary(g => g.Key, g => g.ToList());

            UpdateMetrics();
            BindReferences();
            ApplyFilters();
            BindTriggers();
            UpdateEnvironmentLabel();
            UpdatePlatformLabel();
            UpdateCommandState();

            SetStatus(string.Format(
                "Audit complete ({0}) at {1:HH:mm} UTC: {2} flows, {3} connection references, {4} findings. Connection health: {5}",
                _snapshot.ScopeDescription, _snapshot.CapturedOnUtc, _snapshot.Flows.Count, _snapshot.ConnectionReferences.Count,
                _snapshot.Findings.Count, _snapshot.ConnectionHealthNote));
        }

        private void ApplyFilters()
        {
            if (_snapshot == null)
            {
                return;
            }

            var search = (_txtSearch.Text ?? string.Empty).Trim();
            var minSeverity = SelectedMinimumSeverity();
            var issuesOnly = _btnIssuesOnly.Checked;

            var flowRows = new List<FlowRow>();
            foreach (var flow in _snapshot.Flows)
            {
                var findings = FindingsFor(flow.WorkflowId);
                var worst = findings.Count > 0 ? findings.Max(f => f.Severity) : (Severity?)null;

                if (issuesOnly && (!worst.HasValue || worst.Value == Severity.Info)) continue;
                if (minSeverity.HasValue && (!worst.HasValue || worst.Value < minSeverity.Value)) continue;
                if (!MatchesSearch(flow, search)) continue;

                flowRows.Add(new FlowRow
                {
                    WorkflowId = flow.WorkflowId,
                    Flow = flow,
                    Health = worst.HasValue ? worst.Value.ToString() : "No findings",
                    HealthRank = worst.HasValue ? (int)worst.Value + 1 : 0,
                    Name = flow.Name,
                    State = flow.State.ToString(),
                    Owner = flow.OwnerName + (flow.OwnerIsDisabled == true ? " (disabled)" : string.Empty),
                    Solutions = string.Join(", ", flow.Solutions),
                    Connectors = flow.References.Count,
                    Findings = findings.Count(f => f.Severity > Severity.Info),
                    ModifiedOn = flow.ModifiedOn.HasValue ? flow.ModifiedOn.Value.ToLocalTime() : (DateTime?)null
                });
            }

            var selected = SelectedFlow();
            var selectedId = selected != null ? selected.WorkflowId : (Guid?)null;
            _gridFlows.DataSource = new SortableBindingList<FlowRow>(
                flowRows.OrderByDescending(r => r.HealthRank).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase));
            Weights(_gridFlows, new Dictionary<string, float>
            {
                { "Health", 10 }, { "Name", 34 }, { "State", 9 }, { "Owner", 18 }, { "Solutions", 16 },
                { "Connectors", 8 }, { "Findings", 7 }, { "ModifiedOn", 12 }
            });
            ReselectFlow(selectedId);

            var findingRows = _snapshot.Findings
                .Where(f => !minSeverity.HasValue || f.Severity >= minSeverity.Value)
                .Where(f => !issuesOnly || f.Severity > Severity.Info)
                .Where(f => MatchesSearch(f, search))
                .Select(f => new FindingRow
                {
                    Finding = f,
                    Severity = f.Severity.ToString(),
                    SeverityRank = (int)f.Severity,
                    Status = f.Status.ToString(),
                    RuleId = f.RuleId,
                    Flow = f.FlowName,
                    Reference = f.ConnectionReferenceLogicalName,
                    Title = f.Title,
                    Action = f.RecommendedAction
                })
                .ToList();

            _gridFindings.DataSource = new SortableBindingList<FindingRow>(findingRows);
            Weights(_gridFindings, new Dictionary<string, float>
            {
                { "Severity", 8 }, { "Status", 9 }, { "RuleId", 7 }, { "Flow", 20 }, { "Reference", 18 },
                { "Title", 20 }, { "Action", 30 }
            });

            _tabFlows.Text = string.Format("Flows ({0})", flowRows.Count);
            _tabFindings.Text = string.Format("Findings ({0})", findingRows.Count);
        }

        private void BindReferences()
        {
            var usage = _snapshot.Flows
                .SelectMany(f => f.References
                    .Where(r => r.Kind == ReferenceUsageKind.ConnectionReference)
                    .Select(r => new { f.WorkflowId, r.ConnectionReferenceLogicalName }))
                .Distinct()
                .GroupBy(x => x.ConnectionReferenceLogicalName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            var rows = _snapshot.ConnectionReferences.Select(r =>
            {
                int count;
                usage.TryGetValue(r.LogicalName ?? string.Empty, out count);
                return new ReferenceRow
                {
                    Reference = r,
                    LogicalName = r.LogicalName,
                    DisplayName = r.DisplayName,
                    Connector = r.ConnectorName,
                    Bound = r.IsBound ? "Yes" : "No",
                    Active = r.IsActive ? "Yes" : "No",
                    Managed = r.IsManaged ? "Yes" : "No",
                    UsedBy = count,
                    Health = HealthText(r),
                    HealthRank = HealthRank(r),
                    HealthDetail = r.HealthDetail
                };
            }).ToList();

            _gridReferences.DataSource = new SortableBindingList<ReferenceRow>(rows);
            Weights(_gridReferences, new Dictionary<string, float>
            {
                { "LogicalName", 24 }, { "DisplayName", 18 }, { "Connector", 15 }, { "Bound", 7 },
                { "Active", 6 }, { "Managed", 7 }, { "UsedBy", 7 }, { "Health", 10 }, { "HealthDetail", 18 }
            });
            _tabReferences.Text = string.Format("Connection references ({0})", rows.Count);
        }

        private void ShowFlowDetails()
        {
            var flow = SelectedFlow();
            _gridRuns.DataSource = null;
            _lblRuns.Text = string.Empty;

            if (flow == null || _snapshot == null)
            {
                _gridFlowConnectors.DataSource = null;
                _txtDetails.Clear();
                UpdateCommandState();
                return;
            }

            var connectorRows = flow.References.Select(r => new FlowConnectorRow
            {
                Connector = r.ApiName,
                Binding = r.Kind == ReferenceUsageKind.ConnectionReference ? "Connection reference"
                        : r.Kind == ReferenceUsageKind.EmbeddedConnection ? "Embedded connection"
                        : "Unrecognised",
                Reference = r.ConnectionReferenceLogicalName,
                Status = DescribeUsage(r)
            }).ToList();

            _gridFlowConnectors.DataSource = new SortableBindingList<FlowConnectorRow>(connectorRows);
            Weights(_gridFlowConnectors, new Dictionary<string, float>
            {
                { "Connector", 28 }, { "Binding", 20 }, { "Reference", 32 }, { "Status", 20 }
            });

            var findings = FindingsFor(flow.WorkflowId);

            _txtDetails.SuspendLayout();
            _txtDetails.Clear();
            AppendLine(_txtDetails, flow.Name, bold: true, size: 1.15f);
            AppendLine(_txtDetails, string.Format("Id: {0}", flow.WorkflowId));
            AppendLine(_txtDetails, string.Format("State: {0}    Owner: {1}{2} ({3})", flow.State, flow.OwnerName, flow.OwnerIsDisabled == true ? " [disabled]" : string.Empty, flow.OwnerType));
            AppendLine(_txtDetails, string.Format("Solutions: {0}", flow.Solutions.Count > 0 ? string.Join(", ", flow.Solutions) : "(none besides Default)"));
            AppendLine(_txtDetails, string.Format("Managed: {0}    Modified: {1}", flow.IsManaged ? "Yes" : "No", flow.ModifiedOn.HasValue ? flow.ModifiedOn.Value.ToLocalTime().ToString("g") : "-"));
            if (flow.DataverseTrigger != null)
            {
                var trigger = flow.DataverseTrigger;
                AppendLine(_txtDetails, string.Format(
                    "Dataverse trigger: table {0}, {1}, scope {2}{3}",
                    trigger.TableName,
                    (DataverseTriggerInfo.MessageName(trigger.Message) ?? "-").ToLowerInvariant(),
                    DataverseTriggerInfo.ScopeName(trigger.Scope) ?? "-",
                    string.IsNullOrEmpty(trigger.FilterExpression) ? string.Empty : ", row filter: " + trigger.FilterExpression));

                if (_snapshot.TriggerRegistrationsChecked)
                {
                    var registrations = (_snapshot.TriggerRegistrations ?? new List<TriggerRegistrationInfo>()).Where(r => r.WorkflowId == flow.WorkflowId).ToList();
                    AppendLine(_txtDetails, registrations.Count == 0
                        ? "Trigger registration: none found (see the Triggers tab)."
                        : "Trigger registration owner: " + string.Join("; ", registrations.Select(r => r.OwnerName + " (" + r.OwnerState + ")")));
                }
            }

            if (flow.TriggerConditions.Count > 0)
            {
                AppendLine(_txtDetails, "Trigger conditions: " + string.Join("  AND  ", flow.TriggerConditions));
            }

            AppendLine(_txtDetails, string.Empty);

            if (findings.Count == 0)
            {
                AppendLine(_txtDetails, _snapshot.ConnectionHealthChecked
                    ? "No findings."
                    : "No findings. Connection health was not checked (sign in to Power Platform and re-run the audit).", italic: true);
            }

            foreach (var finding in findings.OrderByDescending(f => f.Severity))
            {
                AppendLine(_txtDetails, string.Format("[{0}] {1} - {2} ({3})", finding.Severity, finding.RuleId, finding.Title, finding.Status), bold: true, color: SeverityTextColor(finding.Severity));
                AppendLine(_txtDetails, finding.Description);
                if (!string.IsNullOrEmpty(finding.RecommendedAction))
                {
                    AppendLine(_txtDetails, "Recommended: " + finding.RecommendedAction);
                }
                if (finding.Evidence.Count > 0)
                {
                    AppendLine(_txtDetails, "Evidence: " + string.Join("; ", finding.Evidence.Select(kv => kv.Key + " = " + kv.Value)), color: SystemColors.GrayText);
                }
                AppendLine(_txtDetails, string.Empty);
            }

            _txtDetails.SelectionStart = 0;
            _txtDetails.ScrollToCaret();
            _txtDetails.ResumeLayout();
            UpdateCommandState();
        }

        private string DescribeUsage(FlowReferenceUsage usage)
        {
            if (usage.Kind == ReferenceUsageKind.EmbeddedConnection) return "Not portable";
            if (usage.Kind == ReferenceUsageKind.Unknown) return "Not checked";

            var reference = FindReference(usage.ConnectionReferenceLogicalName);
            if (reference == null) return "Missing reference";
            if (!reference.IsActive) return "Reference inactive";
            if (!reference.IsBound) return "No connection";
            if (!string.IsNullOrEmpty(reference.ConnectorName) && !string.IsNullOrEmpty(usage.ApiName)
                && !string.Equals(reference.ConnectorName, usage.ApiName, StringComparison.OrdinalIgnoreCase))
            {
                return "Connector mismatch";
            }

            switch (reference.HealthState)
            {
                case ConnectionHealthState.Connected: return "Connected";
                case ConnectionHealthState.Error: return "Connection error";
                case ConnectionHealthState.NotFound: return "Connection deleted";
                case ConnectionHealthState.NotVisible: return "Bound (not visible)";
                default: return "Bound (not verified)";
            }
        }

        private void UpdateMetrics()
        {
            var flowsWithIssues = _findingsByFlow.Count(kv => kv.Value.Any(f => f.Severity > Severity.Info));

            _mFlows.Text = "Flows: " + _snapshot.Flows.Count;
            _mFlowsWithIssues.Text = "Flows with issues: " + flowsWithIssues;
            _mCritical.Text = "Critical: " + _snapshot.Findings.Count(f => f.Severity == Severity.Critical);
            _mHigh.Text = "High: " + _snapshot.Findings.Count(f => f.Severity == Severity.High);
            _mWarning.Text = "Warnings: " + _snapshot.Findings.Count(f => f.Severity == Severity.Warning);
            _mReferences.Text = "Connection references: " + _snapshot.ConnectionReferences.Count;
        }

        private void ClearSnapshot()
        {
            _snapshot = null;
            _knownConnections = new List<ConnectionStatusInfo>();
            _findingsByFlow = new Dictionary<Guid, List<AuditFinding>>();
            _gridFlows.DataSource = null;
            _gridFlowConnectors.DataSource = null;
            _gridReferences.DataSource = null;
            _gridFindings.DataSource = null;
            _gridRuns.DataSource = null;
            _txtDetails.Clear();
            ClearTriggers();

            foreach (var metric in new[] { _mFlows, _mFlowsWithIssues, _mCritical, _mHigh, _mWarning, _mReferences })
            {
                metric.Text = (metric.Tag as string) + ": -";
            }

            _tabFlows.Text = "Flows";
            _tabReferences.Text = "Connection references";
            _tabFindings.Text = "Findings";
        }

        #endregion

        #region Helpers

        private List<AuditFinding> FindingsFor(Guid workflowId)
        {
            List<AuditFinding> findings;
            return _findingsByFlow.TryGetValue(workflowId, out findings) ? findings : new List<AuditFinding>();
        }

        private ConnectionReferenceInfo FindReference(string logicalName)
        {
            if (_snapshot == null || string.IsNullOrEmpty(logicalName)) return null;
            return _snapshot.ConnectionReferences.FirstOrDefault(r => string.Equals(r.LogicalName, logicalName, StringComparison.OrdinalIgnoreCase));
        }

        private static string HealthText(ConnectionReferenceInfo reference)
        {
            if (!reference.IsBound) return "No connection";
            switch (reference.HealthState)
            {
                case ConnectionHealthState.Connected: return "Connected";
                case ConnectionHealthState.Error: return "Error";
                case ConnectionHealthState.NotFound: return "Not found";
                case ConnectionHealthState.NotVisible: return "Not visible";
                default: return "Not checked";
            }
        }

        private static int HealthRank(ConnectionReferenceInfo reference)
        {
            if (!reference.IsBound) return 4;
            switch (reference.HealthState)
            {
                case ConnectionHealthState.Error:
                case ConnectionHealthState.NotFound: return 5;
                case ConnectionHealthState.NotVisible: return 2;
                case ConnectionHealthState.Connected: return 0;
                default: return 1;
            }
        }

        private static bool MatchesSearch(FlowInventoryItem flow, string search)
        {
            if (string.IsNullOrEmpty(search)) return true;

            return Contains(flow.Name, search)
                   || Contains(flow.OwnerName, search)
                   || flow.WorkflowId.ToString().IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0
                   || flow.Solutions.Any(s => Contains(s, search))
                   || flow.References.Any(r => Contains(r.ApiName, search) || Contains(r.ConnectionReferenceLogicalName, search));
        }

        private static bool MatchesSearch(AuditFinding finding, string search)
        {
            if (string.IsNullOrEmpty(search)) return true;

            return Contains(finding.FlowName, search)
                   || Contains(finding.ConnectionReferenceLogicalName, search)
                   || Contains(finding.RuleId, search)
                   || Contains(finding.Title, search);
        }

        private static bool Contains(string value, string search)
        {
            return value != null && value.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private Severity? SelectedMinimumSeverity()
        {
            var item = _cboSeverity.SelectedItem as SeverityFilterItem;
            return item != null ? item.Minimum : null;
        }

        private FlowInventoryItem SelectedFlow()
        {
            if (_gridFlows.CurrentRow == null) return null;
            var row = _gridFlows.CurrentRow.DataBoundItem as FlowRow;
            return row != null ? row.Flow : null;
        }

        private List<FlowInventoryItem> SelectedFlows()
        {
            return _gridFlows.SelectedRows
                .Cast<DataGridViewRow>()
                .Select(r => r.DataBoundItem as FlowRow)
                .Where(r => r != null)
                .Select(r => r.Flow)
                .ToList();
        }

        private ConnectionReferenceInfo SelectedReference()
        {
            if (_gridReferences.CurrentRow == null) return null;
            var row = _gridReferences.CurrentRow.DataBoundItem as ReferenceRow;
            return row != null ? row.Reference : null;
        }

        private void ReselectFlow(Guid? workflowId)
        {
            if (workflowId.HasValue)
            {
                foreach (DataGridViewRow row in _gridFlows.Rows)
                {
                    var item = row.DataBoundItem as FlowRow;
                    if (item != null && item.WorkflowId == workflowId.Value)
                    {
                        _gridFlows.ClearSelection();
                        _gridFlows.CurrentCell = row.Cells[0];
                        row.Selected = true;
                        break;
                    }
                }
            }

            ShowFlowDetails();
        }

        private void GoToFlow(Guid workflowId)
        {
            if (_btnIssuesOnly.Checked || _cboSeverity.SelectedIndex > 0 || _txtSearch.Text.Length > 0)
            {
                _btnIssuesOnly.Checked = false;
                _cboSeverity.SelectedIndex = 0;
                _txtSearch.Text = string.Empty;
                ApplyFilters();
            }

            _tabs.SelectedTab = _tabFlows;
            ReselectFlow(workflowId);
        }

        private string EnvironmentDisplayName()
        {
            var detail = ConnectionDetail;
            if (detail == null) return "Not connected";
            return !string.IsNullOrEmpty(detail.OrganizationFriendlyName) ? detail.OrganizationFriendlyName : detail.ConnectionName;
        }

        private string EffectiveEnvironmentId()
        {
            if (!string.IsNullOrWhiteSpace(_settings.EnvironmentIdOverride)) return _settings.EnvironmentIdOverride.Trim();
            if (_snapshot != null && !string.IsNullOrEmpty(_snapshot.EnvironmentId)) return _snapshot.EnvironmentId;
            return _identity != null ? _identity.EnvironmentId : null;
        }

        private void UpdateEnvironmentLabel()
        {
            var detail = ConnectionDetail;
            if (detail == null)
            {
                _lblEnvironment.Text = "Not connected";
                return;
            }

            var environmentId = EffectiveEnvironmentId();
            _lblEnvironment.Text = string.Format(
                "Environment: {0}   {1}{2}",
                EnvironmentDisplayName(),
                detail.WebApplicationUrl,
                string.IsNullOrEmpty(environmentId) ? string.Empty : "   (" + environmentId + ")");
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            UpdateCommandState();
        }

        private void UpdateCommandState()
        {
            var connected = Service != null;
            var hasSnapshot = _snapshot != null;

            _btnRunAudit.Enabled = !_busy;
            _btnLoadSolutions.Enabled = !_busy;
            _cboSolution.Enabled = !_busy && connected;
            _btnExport.Enabled = !_busy && hasSnapshot;
            _btnSignIn.Enabled = !_busy;
            _btnSettings.Enabled = !_busy;
            _btnRepairMode.Enabled = !_busy;

            _btnOpenFlow.Enabled = SelectedFlow() != null && !string.IsNullOrEmpty(EffectiveEnvironmentId());
            _dashboard.SetBusy(_busy);
            UpdateBulkCommandState();
            _btnLoadRuns.Enabled = !_busy && SelectedFlow() != null && IsSignedIn();

            UpdateRepairCommandState();
            UpdateCompareCommandState();
        }

        private void SetStatus(string text)
        {
            _lblStatus.Text = text;
        }

        private void AppendLine(RichTextBox box, string text, bool bold = false, bool italic = false, float size = 1f, Color? color = null)
        {
            var style = FontStyle.Regular;
            if (bold) style |= FontStyle.Bold;
            if (italic) style |= FontStyle.Italic;

            box.SelectionStart = box.TextLength;
            box.SelectionLength = 0;
            box.SelectionFont = DetailFont(box, style, size);
            box.SelectionColor = color ?? box.ForeColor;
            box.AppendText((text ?? string.Empty) + Environment.NewLine);
        }

        /// <summary>Fonts are cached: creating a new Font per line would leak GDI handles.</summary>
        private Font DetailFont(Control owner, FontStyle style, float size)
        {
            var key = owner.Font.Name + "|" + style + "|" + size.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Font font;
            if (!_detailFonts.TryGetValue(key, out font))
            {
                font = new Font(owner.Font.FontFamily, owner.Font.Size * size, style);
                _detailFonts.Add(key, font);
            }
            return font;
        }

        private static Color StatusBackColor(string value)
        {
            switch (value)
            {
                case "Critical":
                case "Blocked":
                case "Failed":
                case "Error":
                case "Not found":
                    return Color.FromArgb(248, 215, 218);
                case "High":
                case "No connection":
                    return Color.FromArgb(252, 229, 205);
                case "Warning":
                case "ManualInterventionRequired":
                case "Uncertain":
                    return Color.FromArgb(255, 243, 205);
                case "Unknown":
                case "Skipped":
                case "Not visible":
                case "Not checked":
                    return Color.FromArgb(226, 227, 229);
                case "Info":
                case "Planned":
                    return Color.FromArgb(217, 237, 247);
                case "No findings":
                case "Ready":
                case "Succeeded":
                case "Connected":
                    return Color.FromArgb(212, 237, 218);
                default:
                    return Color.Empty;
            }
        }

        private static Color SeverityTextColor(Severity severity)
        {
            switch (severity)
            {
                case Severity.Critical: return Color.FromArgb(160, 20, 30);
                case Severity.High: return Color.FromArgb(170, 80, 0);
                case Severity.Warning: return Color.FromArgb(130, 100, 0);
                case Severity.Unknown: return Color.DimGray;
                default: return Color.FromArgb(20, 90, 140);
            }
        }

        private static string SafeFileName(string value)
        {
            if (string.IsNullOrEmpty(value)) return "environment";
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (var c in value)
            {
                sb.Append(invalid.Contains(c) || c == ' ' ? '_' : c);
            }
            return sb.ToString();
        }

        private static void Weights(DataGridView grid, Dictionary<string, float> weights)
        {
            foreach (DataGridViewColumn column in grid.Columns)
            {
                float weight;
                if (weights.TryGetValue(column.DataPropertyName, out weight))
                {
                    column.FillWeight = weight;
                }
                column.SortMode = DataGridViewColumnSortMode.Automatic;
            }
        }

        private static void TrySetSplitter(SplitContainer split, double ratio)
        {
            try
            {
                var size = split.Orientation == Orientation.Vertical ? split.Width : split.Height;
                split.SplitterDistance = Math.Max(split.Panel1MinSize, (int)(size * ratio));
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentOutOfRangeException)
            {
            }
        }

        private string SaveFile(string filter, string suggestedName)
        {
            using (var dialog = new SaveFileDialog { Filter = filter, FileName = suggestedName, OverwritePrompt = true })
            {
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
            }
        }

        private void ExportWith(string filter, string suggestedName, Action<string> write)
        {
            var path = SaveFile(filter, suggestedName);
            if (path == null)
            {
                return;
            }

            try
            {
                write(path);
                SetStatus("Exported " + path);
            }
            catch (Exception ex)
            {
                LogError("Export failed: {0}", ex);
                MessageBox.Show(this, ex.Message, "Export failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void Export(string kind)
        {
            if (_snapshot == null)
            {
                return;
            }

            var prefix = string.Format("FHRC_{0}_{1:yyyyMMdd_HHmm}_", SafeFileName(_snapshot.EnvironmentName), _snapshot.CapturedOnUtc);
            switch (kind)
            {
                case "findings":
                    ExportWith("CSV file (*.csv)|*.csv", prefix + "findings.csv", p => Reporting.ReportExporter.WriteFindingsCsv(_snapshot, p));
                    break;
                case "inventory":
                    ExportWith("CSV file (*.csv)|*.csv", prefix + "inventory.csv", p => Reporting.ReportExporter.WriteInventoryCsv(_snapshot, p));
                    break;
                default:
                    ExportWith("JSON file (*.json)|*.json", prefix + "snapshot.json", p => Reporting.ReportExporter.WriteSnapshotJson(_snapshot, p));
                    break;
            }
        }

        private sealed class SeverityFilterItem
        {
            public SeverityFilterItem(string text, Severity? minimum)
            {
                Text = text;
                Minimum = minimum;
            }

            public string Text { get; private set; }
            public Severity? Minimum { get; private set; }

            public override string ToString()
            {
                return Text;
            }
        }

        #endregion
    }
}
