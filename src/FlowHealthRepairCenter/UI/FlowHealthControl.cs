using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Dataverse;
using FlowHealthRepairCenter.Reporting;
using McTools.Xrm.Connection;
using Microsoft.Xrm.Sdk;
using XrmToolBox.Extensibility;
using Label = System.Windows.Forms.Label;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>
    /// Audit screen. The layout is built in code (no designer file) so that it stays readable in
    /// source control. All Dataverse calls run in XrmToolBox background workers (WorkAsync);
    /// this class never writes to Dataverse.
    /// </summary>
    public class FlowHealthControl : PluginControlBase
    {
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

        // Header
        private Label _lblEnvironment;
        private Label _mFlows;
        private Label _mFlowsWithIssues;
        private Label _mCritical;
        private Label _mHigh;
        private Label _mWarning;
        private Label _mReferences;

        // Body
        private TabControl _tabs;
        private TabPage _tabFlows;
        private TabPage _tabReferences;
        private TabPage _tabFindings;
        private SplitContainer _flowSplit;
        private SplitContainer _detailSplit;
        private DataGridView _gridFlows;
        private DataGridView _gridFlowConnectors;
        private RichTextBox _txtDetails;
        private DataGridView _gridReferences;
        private DataGridView _gridFindings;

        // Status
        private ToolStripStatusLabel _lblStatus;

        private readonly System.Windows.Forms.Timer _searchDebounce = new System.Windows.Forms.Timer { Interval = 250 };

        private AuditSnapshot _snapshot;
        private Dictionary<Guid, List<AuditFinding>> _findingsByFlow = new Dictionary<Guid, List<AuditFinding>>();
        private bool _busy;

        public FlowHealthControl()
        {
            AutoScaleMode = AutoScaleMode.Font;
            Font = SystemFonts.MessageBoxFont;
            BuildLayout();
            WireEvents();
            UpdateEnvironmentLabel();
            UpdateCommandState();
        }

        #region XrmToolBox lifecycle

        public override void UpdateConnection(IOrganizationService newService, ConnectionDetail detail, string actionName, object parameter)
        {
            base.UpdateConnection(newService, detail, actionName, parameter);

            // A snapshot belongs to one environment. Never show it against another one.
            ClearSnapshot();
            UpdateEnvironmentLabel();
            UpdateCommandState();

            if (newService != null)
            {
                LoadSolutions();
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // SplitterDistance throws if the container is still smaller than the value, so set it only
            // once the control has its real size, and keep the WinForms default otherwise.
            try
            {
                _flowSplit.SplitterDistance = Math.Max(300, (int)(_flowSplit.Width * 0.62));
                _detailSplit.SplitterDistance = Math.Max(120, (int)(_detailSplit.Height * 0.35));
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentOutOfRangeException)
            {
            }
        }

        #endregion

        #region Commands

        private void LoadSolutions()
        {
            var service = Service;
            if (service == null || _busy)
            {
                return;
            }

            SetBusy(true);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Loading solutions...",
                Work = (worker, args) =>
                {
                    args.Result = new SolutionRepository(service).GetVisibleSolutions(CancellationToken.None);
                },
                PostWorkCallBack = args =>
                {
                    SetBusy(false);
                    if (args.Error != null)
                    {
                        LogError("Loading solutions failed: {0}", args.Error);
                        SetStatus("Could not load solutions: " + args.Error.Message);
                        return;
                    }

                    var previous = _cboSolution.SelectedItem as SolutionSummary;
                    var solutions = (IReadOnlyList<SolutionSummary>)args.Result;

                    _cboSolution.BeginUpdate();
                    _cboSolution.Items.Clear();
                    _cboSolution.Items.Add(AllFlowsItem);
                    foreach (var solution in solutions)
                    {
                        _cboSolution.Items.Add(solution);
                    }
                    _cboSolution.EndUpdate();

                    var restore = previous == null
                        ? null
                        : solutions.FirstOrDefault(s => s.Id == previous.Id);
                    _cboSolution.SelectedItem = (object)restore ?? AllFlowsItem;

                    SetStatus(string.Format("{0} solutions loaded. Choose a scope and click Run audit.", solutions.Count));
                }
            });
        }

        private void RunAudit()
        {
            var service = Service;
            if (service == null || _busy)
            {
                return;
            }

            var request = new AuditRequest
            {
                EnvironmentName = EnvironmentDisplayName(),
                EnvironmentUrl = ConnectionDetail != null ? ConnectionDetail.WebApplicationUrl : null,
                Solution = _cboSolution.SelectedItem as SolutionSummary
            };

            SetBusy(true);
            SetStatus("Running audit (read-only)...");

            WorkAsync(new WorkAsyncInfo
            {
                Message = "Running audit (read-only)...",
                IsCancelable = true,
                Work = (worker, args) =>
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
                                // Audit already finished.
                            }
                        },
                        null, 200, 200))
                    {
                        try
                        {
                            args.Result = new FlowAuditService(service).Run(
                                request,
                                cts.Token,
                                (percent, message) => worker.ReportProgress(Math.Max(0, Math.Min(100, percent)), message));
                        }
                        catch (OperationCanceledException)
                        {
                            args.Cancel = true;
                        }
                    }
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

                    _snapshot = (AuditSnapshot)args.Result;
                    LogInfo("Audit {0} completed: {1} flows, {2} findings.", _snapshot.SnapshotId, _snapshot.Flows.Count, _snapshot.Findings.Count);
                    BindSnapshot();
                }
            });
        }

        private void Export(string kind)
        {
            if (_snapshot == null)
            {
                return;
            }

            string filter;
            string suffix;
            switch (kind)
            {
                case "findings":
                    filter = "CSV file (*.csv)|*.csv";
                    suffix = "findings.csv";
                    break;
                case "inventory":
                    filter = "CSV file (*.csv)|*.csv";
                    suffix = "inventory.csv";
                    break;
                default:
                    filter = "JSON file (*.json)|*.json";
                    suffix = "snapshot.json";
                    break;
            }

            using (var dialog = new SaveFileDialog
            {
                Filter = filter,
                FileName = string.Format("FHRC_{0}_{1:yyyyMMdd_HHmm}_{2}", SafeFileName(_snapshot.EnvironmentName), _snapshot.CapturedOnUtc, suffix),
                OverwritePrompt = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    if (kind == "findings") ReportExporter.WriteFindingsCsv(_snapshot, dialog.FileName);
                    else if (kind == "inventory") ReportExporter.WriteInventoryCsv(_snapshot, dialog.FileName);
                    else ReportExporter.WriteSnapshotJson(_snapshot, dialog.FileName);

                    SetStatus("Exported " + dialog.FileName);
                }
                catch (Exception ex)
                {
                    LogError("Export failed: {0}", ex);
                    MessageBox.Show(this, ex.Message, "Export failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
            UpdateCommandState();

            SetStatus(string.Format(
                "Audit complete ({0}) at {1:HH:mm} UTC: {2} flows, {3} connection references, {4} findings. Connection health is not verified in this version.",
                _snapshot.ScopeDescription, _snapshot.CapturedOnUtc, _snapshot.Flows.Count, _snapshot.ConnectionReferences.Count, _snapshot.Findings.Count));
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

            // Flows
            var flowRows = new List<FlowRow>();
            foreach (var flow in _snapshot.Flows)
            {
                List<AuditFinding> findings;
                _findingsByFlow.TryGetValue(flow.WorkflowId, out findings);
                findings = findings ?? new List<AuditFinding>();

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

            var selectedId = SelectedFlow() != null ? SelectedFlow().WorkflowId : (Guid?)null;
            _gridFlows.DataSource = new SortableBindingList<FlowRow>(
                flowRows.OrderByDescending(r => r.HealthRank).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase));
            Weights(_gridFlows, new Dictionary<string, float>
            {
                { "Health", 10 }, { "Name", 34 }, { "State", 9 }, { "Owner", 18 }, { "Solutions", 16 },
                { "Connectors", 8 }, { "Findings", 7 }, { "ModifiedOn", 12 }
            });
            ReselectFlow(selectedId);

            // Findings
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
                    LogicalName = r.LogicalName,
                    DisplayName = r.DisplayName,
                    Connector = r.ConnectorName,
                    Bound = r.IsBound ? "Yes" : "No",
                    Active = r.IsActive ? "Yes" : "No",
                    Managed = r.IsManaged ? "Yes" : "No",
                    UsedBy = count,
                    Health = r.IsBound ? "Not checked" : "No connection"
                };
            }).ToList();

            _gridReferences.DataSource = new SortableBindingList<ReferenceRow>(rows);
            Weights(_gridReferences, new Dictionary<string, float>
            {
                { "LogicalName", 26 }, { "DisplayName", 22 }, { "Connector", 18 }, { "Bound", 8 },
                { "Active", 6 }, { "Managed", 7 }, { "UsedBy", 8 }, { "Health", 10 }
            });
            _tabReferences.Text = string.Format("Connection references ({0})", rows.Count);
        }

        private void ShowFlowDetails()
        {
            var flow = SelectedFlow();
            if (flow == null || _snapshot == null)
            {
                _gridFlowConnectors.DataSource = null;
                _txtDetails.Clear();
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

            List<AuditFinding> findings;
            _findingsByFlow.TryGetValue(flow.WorkflowId, out findings);
            findings = findings ?? new List<AuditFinding>();

            _txtDetails.SuspendLayout();
            _txtDetails.Clear();
            AppendLine(flow.Name, bold: true, size: 1.15f);
            AppendLine(string.Format("Id: {0}", flow.WorkflowId));
            AppendLine(string.Format("State: {0}    Owner: {1}{2} ({3})", flow.State, flow.OwnerName, flow.OwnerIsDisabled == true ? " [disabled]" : string.Empty, flow.OwnerType));
            AppendLine(string.Format("Solutions: {0}", flow.Solutions.Count > 0 ? string.Join(", ", flow.Solutions) : "(none besides Default)"));
            AppendLine(string.Format("Managed: {0}    Modified: {1}", flow.IsManaged ? "Yes" : "No", flow.ModifiedOn.HasValue ? flow.ModifiedOn.Value.ToLocalTime().ToString("g") : "-"));
            AppendLine(string.Empty);

            if (findings.Count == 0)
            {
                AppendLine("No findings. Note: connection health (whether each connection still works) is not verified in this version.", italic: true);
            }

            foreach (var finding in findings.OrderByDescending(f => f.Severity))
            {
                AppendLine(string.Format("[{0}] {1} - {2} ({3})", finding.Severity, finding.RuleId, finding.Title, finding.Status), bold: true, color: SeverityTextColor(finding.Severity));
                AppendLine(finding.Description);
                if (!string.IsNullOrEmpty(finding.RecommendedAction))
                {
                    AppendLine("Recommended: " + finding.RecommendedAction);
                }
                if (finding.Evidence.Count > 0)
                {
                    AppendLine("Evidence: " + string.Join("; ", finding.Evidence.Select(kv => kv.Key + " = " + kv.Value)), color: SystemColors.GrayText);
                }
                AppendLine(string.Empty);
            }

            _txtDetails.SelectionStart = 0;
            _txtDetails.ScrollToCaret();
            _txtDetails.ResumeLayout();
        }

        private string DescribeUsage(FlowReferenceUsage usage)
        {
            if (usage.Kind == ReferenceUsageKind.EmbeddedConnection) return "Not portable";
            if (usage.Kind == ReferenceUsageKind.Unknown) return "Not checked";

            var reference = _snapshot.ConnectionReferences.FirstOrDefault(r =>
                string.Equals(r.LogicalName, usage.ConnectionReferenceLogicalName, StringComparison.OrdinalIgnoreCase));

            if (reference == null) return "Missing reference";
            if (!reference.IsActive) return "Reference inactive";
            if (!reference.IsBound) return "No connection";
            if (!string.IsNullOrEmpty(reference.ConnectorName) && !string.IsNullOrEmpty(usage.ApiName)
                && !string.Equals(reference.ConnectorName, usage.ApiName, StringComparison.OrdinalIgnoreCase))
            {
                return "Connector mismatch";
            }

            return "Bound (not verified)";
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
            _findingsByFlow = new Dictionary<Guid, List<AuditFinding>>();
            _gridFlows.DataSource = null;
            _gridFlowConnectors.DataSource = null;
            _gridReferences.DataSource = null;
            _gridFindings.DataSource = null;
            _txtDetails.Clear();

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

        private void ReselectFlow(Guid? workflowId)
        {
            if (!workflowId.HasValue)
            {
                ShowFlowDetails();
                return;
            }

            foreach (DataGridViewRow row in _gridFlows.Rows)
            {
                var item = row.DataBoundItem as FlowRow;
                if (item != null && item.WorkflowId == workflowId.Value)
                {
                    _gridFlows.CurrentCell = row.Cells[0];
                    break;
                }
            }

            ShowFlowDetails();
        }

        private void GoToFlow(Guid workflowId)
        {
            if (_btnIssuesOnly.Checked || _cboSeverity.SelectedIndex > 0 || _txtSearch.Text.Length > 0)
            {
                // Make sure the flow is visible in the flow list.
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

        private void UpdateEnvironmentLabel()
        {
            var detail = ConnectionDetail;
            _lblEnvironment.Text = detail == null
                ? "Not connected"
                : string.Format("Environment: {0}   {1}", EnvironmentDisplayName(), detail.WebApplicationUrl);
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            UpdateCommandState();
        }

        private void UpdateCommandState()
        {
            var connected = Service != null;
            _btnRunAudit.Enabled = !_busy;
            _btnLoadSolutions.Enabled = !_busy;
            _cboSolution.Enabled = !_busy && connected;
            _btnExport.Enabled = !_busy && _snapshot != null;
        }

        private void SetStatus(string text)
        {
            _lblStatus.Text = text;
        }

        private void AppendLine(string text, bool bold = false, bool italic = false, float size = 1f, Color? color = null)
        {
            var style = FontStyle.Regular;
            if (bold) style |= FontStyle.Bold;
            if (italic) style |= FontStyle.Italic;

            _txtDetails.SelectionStart = _txtDetails.TextLength;
            _txtDetails.SelectionLength = 0;
            _txtDetails.SelectionFont = DetailFont(style, size);
            _txtDetails.SelectionColor = color ?? _txtDetails.ForeColor;
            _txtDetails.AppendText(text + Environment.NewLine);
        }

        private readonly Dictionary<string, Font> _detailFonts = new Dictionary<string, Font>();

        /// <summary>Fonts are cached: creating a new Font per line would leak GDI handles.</summary>
        private Font DetailFont(FontStyle style, float size)
        {
            var key = style + "|" + size.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Font font;
            if (!_detailFonts.TryGetValue(key, out font))
            {
                font = new Font(_txtDetails.Font.FontFamily, _txtDetails.Font.Size * size, style);
                _detailFonts.Add(key, font);
            }
            return font;
        }

        private static Color SeverityBackColor(string severity)
        {
            switch (severity)
            {
                case "Critical": return Color.FromArgb(248, 215, 218);
                case "High": return Color.FromArgb(252, 229, 205);
                case "Warning": return Color.FromArgb(255, 243, 205);
                case "Unknown": return Color.FromArgb(226, 227, 229);
                case "Info": return Color.FromArgb(217, 237, 247);
                case "No findings": return Color.FromArgb(212, 237, 218);
                default: return Color.Empty;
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

        #region Layout

        private void BuildLayout()
        {
            SuspendLayout();

            // ---- Toolbar
            _toolStrip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 2, 4, 2) };
            _btnClose = new ToolStripButton("Close") { ToolTipText = "Close this tool" };
            _cboSolution = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 300, ToolTipText = "Audit scope" };
            _cboSolution.Items.Add(AllFlowsItem);
            _cboSolution.SelectedIndex = 0;
            _btnLoadSolutions = new ToolStripButton("Reload solutions");
            _btnRunAudit = new ToolStripButton("Run audit") { Font = new Font(_toolStrip.Font, FontStyle.Bold), ToolTipText = "Read-only: nothing is changed in the environment" };
            _txtSearch = new ToolStripTextBox { AutoSize = false, Width = 200, ToolTipText = "Search flow, owner, solution, connector or reference" };
            _cboSeverity = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 150 };
            _cboSeverity.Items.AddRange(new object[]
            {
                new SeverityFilterItem("All severities", null),
                new SeverityFilterItem("Critical only", Severity.Critical),
                new SeverityFilterItem("High or worse", Severity.High),
                new SeverityFilterItem("Warning or worse", Severity.Warning),
                new SeverityFilterItem("Unknown or worse", Severity.Unknown)
            });
            _cboSeverity.SelectedIndex = 0;
            _btnIssuesOnly = new ToolStripButton("Issues only") { CheckOnClick = true, ToolTipText = "Hide flows with no findings or only informational findings" };
            _btnExport = new ToolStripDropDownButton("Export");
            _btnExport.DropDownItems.Add("Findings (CSV)...", null, (s, e) => Export("findings"));
            _btnExport.DropDownItems.Add("Flow inventory (CSV)...", null, (s, e) => Export("inventory"));
            _btnExport.DropDownItems.Add("Audit snapshot (JSON)...", null, (s, e) => Export("snapshot"));

            _toolStrip.Items.AddRange(new ToolStripItem[]
            {
                _btnClose,
                new ToolStripSeparator(),
                new ToolStripLabel("Scope:"),
                _cboSolution,
                _btnLoadSolutions,
                new ToolStripSeparator(),
                _btnRunAudit,
                new ToolStripSeparator(),
                new ToolStripLabel("Search:"),
                _txtSearch,
                _cboSeverity,
                _btnIssuesOnly,
                new ToolStripSeparator(),
                _btnExport
            });

            // ---- Header (environment + metrics)
            var header = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Padding = new Padding(6, 6, 6, 2)
            };
            _lblEnvironment = new Label { AutoSize = true, Margin = new Padding(2, 6, 12, 2), Font = new Font(Font, FontStyle.Bold) };
            var readOnlyBadge = new Label
            {
                AutoSize = true,
                Text = "READ-ONLY",
                BackColor = Color.FromArgb(0, 102, 204),
                ForeColor = Color.White,
                Padding = new Padding(6, 2, 6, 2),
                Margin = new Padding(2, 4, 16, 2)
            };
            header.Controls.Add(_lblEnvironment);
            header.Controls.Add(readOnlyBadge);
            header.Controls.Add(_mFlows = Metric("Flows"));
            header.Controls.Add(_mFlowsWithIssues = Metric("Flows with issues"));
            header.Controls.Add(_mCritical = Metric("Critical", Color.FromArgb(248, 215, 218)));
            header.Controls.Add(_mHigh = Metric("High", Color.FromArgb(252, 229, 205)));
            header.Controls.Add(_mWarning = Metric("Warnings", Color.FromArgb(255, 243, 205)));
            header.Controls.Add(_mReferences = Metric("Connection references"));

            // ---- Tabs
            _tabs = new TabControl { Dock = DockStyle.Fill };
            _tabFlows = new TabPage("Flows");
            _tabReferences = new TabPage("Connection references");
            _tabFindings = new TabPage("Findings");
            _tabs.TabPages.AddRange(new[] { _tabFlows, _tabReferences, _tabFindings });

            // Flows tab: list on the left, details on the right
            _gridFlows = CreateGrid();
            _gridFlowConnectors = CreateGrid();
            _txtDetails = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = SystemColors.Window,
                DetectUrls = false,
                WordWrap = true
            };

            _detailSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            var detailSplit = _detailSplit;
            detailSplit.Panel1.Controls.Add(_gridFlowConnectors);
            detailSplit.Panel1.Controls.Add(SectionLabel("Connectors used by the selected flow"));
            detailSplit.Panel2.Controls.Add(_txtDetails);
            detailSplit.Panel2.Controls.Add(SectionLabel("Findings and evidence"));

            _flowSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            _flowSplit.Panel1.Controls.Add(_gridFlows);
            _flowSplit.Panel2.Controls.Add(detailSplit);
            _tabFlows.Controls.Add(_flowSplit);

            _gridReferences = CreateGrid();
            _tabReferences.Controls.Add(_gridReferences);

            _gridFindings = CreateGrid();
            _tabFindings.Controls.Add(_gridFindings);

            // ---- Status bar
            var statusStrip = new StatusStrip();
            _lblStatus = new ToolStripStatusLabel("Connect to an environment, choose a scope and click Run audit.") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            statusStrip.Items.Add(_lblStatus);

            // Docking order: the Fill control is added first, then edges (last added docks first).
            Controls.Add(_tabs);
            Controls.Add(header);
            Controls.Add(_toolStrip);
            Controls.Add(statusStrip);

            Size = new Size(1200, 750);
            ResumeLayout(true);
        }

        private Label Metric(string name, Color? back = null)
        {
            return new Label
            {
                AutoSize = true,
                Tag = name,
                Text = name + ": -",
                BackColor = back ?? Color.FromArgb(235, 238, 242),
                Padding = new Padding(8, 3, 8, 3),
                Margin = new Padding(2, 3, 6, 3)
            };
        }

        private Label SectionLabel(string text)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Top,
                Height = 22,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(4, 0, 0, 0),
                Font = new Font(Font, FontStyle.Bold),
                BackColor = SystemColors.ControlLight
            };
        }

        private static DataGridView CreateGrid()
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                RowHeadersVisible = false,
                AutoGenerateColumns = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = SystemColors.Window,
                BorderStyle = BorderStyle.None,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
            };

            // Double buffering keeps large grids from flickering while scrolling.
            var property = typeof(DataGridView).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);
            if (property != null)
            {
                property.SetValue(grid, true, null);
            }

            return grid;
        }

        private void WireEvents()
        {
            _btnClose.Click += (s, e) => CloseTool();
            _btnLoadSolutions.Click += (s, e) => ExecuteMethod(LoadSolutions);
            _btnRunAudit.Click += (s, e) => ExecuteMethod(RunAudit);

            _txtSearch.TextChanged += (s, e) =>
            {
                _searchDebounce.Stop();
                _searchDebounce.Start();
            };
            _searchDebounce.Tick += (s, e) =>
            {
                _searchDebounce.Stop();
                ApplyFilters();
            };
            _cboSeverity.SelectedIndexChanged += (s, e) => ApplyFilters();
            _btnIssuesOnly.CheckedChanged += (s, e) => ApplyFilters();

            _gridFlows.SelectionChanged += (s, e) => ShowFlowDetails();
            _gridFlows.CellFormatting += (s, e) => ColorSeverityCell(_gridFlows, e, "Health");
            _gridFindings.CellFormatting += (s, e) => ColorSeverityCell(_gridFindings, e, "Severity");
            _gridFindings.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                var row = _gridFindings.Rows[e.RowIndex].DataBoundItem as FindingRow;
                if (row != null && row.Finding.WorkflowId.HasValue)
                {
                    GoToFlow(row.Finding.WorkflowId.Value);
                }
            };
            _gridReferences.CellFormatting += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
                var column = _gridReferences.Columns[e.ColumnIndex].DataPropertyName;
                if ((column == "Bound" || column == "Active") && "No".Equals(e.Value))
                {
                    e.CellStyle.BackColor = SeverityBackColor("High");
                }
            };

            Disposed += (s, e) =>
            {
                _searchDebounce.Dispose();
                foreach (var font in _detailFonts.Values)
                {
                    font.Dispose();
                }
            };
        }

        private static void ColorSeverityCell(DataGridView grid, DataGridViewCellFormattingEventArgs e, string propertyName)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (grid.Columns[e.ColumnIndex].DataPropertyName != propertyName) return;

            var color = SeverityBackColor(e.Value as string);
            if (color != Color.Empty)
            {
                e.CellStyle.BackColor = color;
                e.CellStyle.SelectionBackColor = ControlPaint.Dark(color, 0.1f);
                e.CellStyle.SelectionForeColor = Color.Black;
            }
        }

        #endregion
    }
}
