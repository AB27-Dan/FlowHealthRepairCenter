using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Models;
using Label = System.Windows.Forms.Label;

namespace FlowHealthRepairCenter.UI
{
    public partial class FlowHealthControl
    {
        private void BuildLayout()
        {
            SuspendLayout();

            // ---- Main toolbar
            _toolStrip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 2, 4, 2) };
            _btnClose = new ToolStripButton("Close") { ToolTipText = "Close this tool" };
            _cboSolution = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 280, ToolTipText = "Audit scope" };
            _cboSolution.Items.Add(AllFlowsItem);
            _cboSolution.SelectedIndex = 0;
            _btnLoadSolutions = new ToolStripButton("Reload") { ToolTipText = "Reload solutions" };
            _btnRunAudit = new ToolStripButton("Run audit") { Font = new Font(_toolStrip.Font, FontStyle.Bold), ToolTipText = "Read-only: nothing is changed in the environment" };
            _txtSearch = new ToolStripTextBox { AutoSize = false, Width = 180, ToolTipText = "Search flow, owner, solution, connector or reference" };
            _cboSeverity = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 140 };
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
            _btnExport.DropDownItems.Add("Audit snapshot (JSON, usable as compare baseline)...", null, (s, e) => Export("snapshot"));

            _btnSignIn = new ToolStripDropDownButton("Power Platform") { ToolTipText = "Sign in to check connection health and run history" };
            _miSignIn = new ToolStripMenuItem("Sign in (device code)...");
            _miSignOut = new ToolStripMenuItem("Sign out");
            _btnSignIn.DropDownItems.AddRange(new ToolStripItem[] { _miSignIn, _miSignOut });

            _btnRepairMode = new ToolStripButton("Repair mode") { CheckOnClick = false, ToolTipText = "Enable planning and executing approved repairs" };
            _btnSettings = new ToolStripButton("Settings");

            _toolStrip.Items.AddRange(new ToolStripItem[]
            {
                _btnClose,
                new ToolStripSeparator(),
                new ToolStripLabel("Scope:"),
                _cboSolution,
                _btnLoadSolutions,
                _btnRunAudit,
                new ToolStripSeparator(),
                new ToolStripLabel("Search:"),
                _txtSearch,
                _cboSeverity,
                _btnIssuesOnly,
                new ToolStripSeparator(),
                _btnExport,
                new ToolStripSeparator(),
                _btnSignIn,
                _btnRepairMode,
                _btnSettings
            });

            // ---- Header
            var header = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Padding = new Padding(6, 6, 6, 2)
            };
            _lblEnvironment = new Label { AutoSize = true, Margin = new Padding(2, 6, 10, 2), Font = new Font(Font, FontStyle.Bold) };
            _lblModeBadge = new Label { AutoSize = true, ForeColor = Color.White, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(2, 4, 10, 2) };
            _lblPlatform = new Label { AutoSize = true, Margin = new Padding(2, 6, 16, 2), ForeColor = SystemColors.GrayText };
            header.Controls.Add(_lblEnvironment);
            header.Controls.Add(_lblModeBadge);
            header.Controls.Add(_lblPlatform);

            // Publisher link, always visible next to the environment information.
            var site = new LinkLabel
            {
                Text = PublisherSite,
                AutoSize = true,
                Margin = new Padding(2, 6, 16, 2),
                LinkBehavior = LinkBehavior.HoverUnderline
            };
            site.LinkClicked += (s, e) => OpenUrl(PublisherUrl);
            new ToolTip().SetToolTip(site, "Flow Health & Repair Center by " + AuthorName + ", " + PublisherName);
            header.Controls.Add(site);
            header.Controls.Add(_mFlows = Metric("Flows"));
            header.Controls.Add(_mFlowsWithIssues = Metric("Flows with issues"));
            header.Controls.Add(_mCritical = Metric("Critical", StatusBackColor("Critical")));
            header.Controls.Add(_mHigh = Metric("High", StatusBackColor("High")));
            header.Controls.Add(_mWarning = Metric("Warnings", StatusBackColor("Warning")));
            header.Controls.Add(_mReferences = Metric("Connection references"));

            // ---- Tabs
            _tabs = new TabControl { Dock = DockStyle.Fill };
            _tabDashboard = new TabPage("Dashboard");
            _tabBulk = new TabPage("Bulk on/off");
            _tabFlows = new TabPage("Flows");
            _tabReferences = new TabPage("Connection references");
            _tabFindings = new TabPage("Findings");
            _tabTriggers = new TabPage("Triggers") { ToolTipText = "Dataverse trigger registrations and their owners: flows that are On but can't start" };
            _tabRepair = new TabPage("Repair plan");
            _tabExecutions = new TabPage("Executions");
            _tabCompare = new TabPage("Compare");
            _tabs.TabPages.AddRange(new[] { _tabDashboard, _tabFlows, _tabReferences, _tabFindings, _tabTriggers, _tabBulk, _tabRepair, _tabExecutions, _tabCompare });

            _dashboard = new DashboardView { Dock = DockStyle.Fill };
            _tabDashboard.Controls.Add(_dashboard);
            BuildBulkTab();
            BuildFlowsTab();
            BuildReferencesTab();
            _gridFindings = CreateGrid();
            _tabFindings.Controls.Add(_gridFindings);
            BuildTriggersTab();
            BuildRepairTab();
            BuildExecutionsTab();
            BuildCompareTab();

            // ---- Status bar
            var statusStrip = new StatusStrip();
            _lblStatus = new ToolStripStatusLabel("Connect to an environment, choose a scope and click Run audit.") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            statusStrip.Items.Add(_lblStatus);

            var version = typeof(FlowHealthControl).Assembly.GetName().Version;
            var publisher = new ToolStripStatusLabel(string.Format("v{0}  ·  by {1}, {2}  ·  {3}", version, AuthorName, PublisherName, PublisherSite))
            {
                IsLink = true,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Alignment = ToolStripItemAlignment.Right,
                ToolTipText = "Flow Health & Repair Center by " + AuthorName + ", " + PublisherName + " - open " + PublisherUrl
            };
            publisher.Click += (s, e) => OpenUrl(PublisherUrl);
            statusStrip.Items.Add(publisher);

            // Docking order: the Fill control is added first, then edges (last added docks first).
            Controls.Add(_tabs);
            Controls.Add(header);
            Controls.Add(_toolStrip);
            Controls.Add(statusStrip);

            Size = new Size(1280, 800);
            ResumeLayout(true);
        }

        private void BuildFlowsTab()
        {
            _gridFlows = CreateGrid();
            _gridFlows.MultiSelect = true;

            _btnPlanTurnOn = new ToolStripButton("Plan: turn on") { ToolTipText = "Add the selected flows to the repair plan (repair mode)" };
            _btnPlanTurnOff = new ToolStripButton("Plan: turn off") { ToolTipText = "Add the selected flows to the repair plan (repair mode)" };
            _btnOpenFlow = new ToolStripButton("Open in Power Automate");
            var flowActions = SubToolStrip(_btnOpenFlow, new ToolStripSeparator(), _btnPlanTurnOn, _btnPlanTurnOff);

            var left = new Panel { Dock = DockStyle.Fill };
            left.Controls.Add(_gridFlows);
            left.Controls.Add(flowActions);

            _gridFlowConnectors = CreateGrid();
            _txtDetails = CreateDetailsBox();

            _btnLoadRuns = new ToolStripButton("Load recent runs");
            _lblRuns = new ToolStripLabel(string.Empty);
            _gridRuns = CreateGrid();
            var runsPanel = new Panel { Dock = DockStyle.Fill };
            runsPanel.Controls.Add(_gridRuns);
            runsPanel.Controls.Add(SubToolStrip(_btnLoadRuns, _lblRuns));

            var detailTabs = new TabControl { Dock = DockStyle.Fill };
            var findingsPage = new TabPage("Findings and evidence");
            findingsPage.Controls.Add(_txtDetails);
            var runsPage = new TabPage("Run history");
            runsPage.Controls.Add(runsPanel);
            detailTabs.TabPages.AddRange(new[] { findingsPage, runsPage });

            _detailSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            _detailSplit.Panel1.Controls.Add(_gridFlowConnectors);
            _detailSplit.Panel1.Controls.Add(SectionLabel("Connectors used by the selected flow"));
            _detailSplit.Panel2.Controls.Add(detailTabs);

            _flowSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            _flowSplit.Panel1.Controls.Add(left);
            _flowSplit.Panel2.Controls.Add(_detailSplit);
            _tabFlows.Controls.Add(_flowSplit);
        }

        private void BuildReferencesTab()
        {
            _gridReferences = CreateGrid();
            _btnPlanRebind = new ToolStripButton("Plan: rebind connection...") { ToolTipText = "Choose a new connection for the selected reference (repair mode)" };
            _tabReferences.Controls.Add(_gridReferences);
            _tabReferences.Controls.Add(SubToolStrip(_btnPlanRebind));
        }

        private void BuildRepairTab()
        {
            _btnPreflight = new ToolStripButton("Run preflight") { ToolTipText = "Validate every item against live data (read-only)" };
            _btnExecute = new ToolStripButton("Approve and execute...") { Font = new Font(Font, FontStyle.Bold) };
            _btnRemoveItem = new ToolStripButton("Remove item");
            _btnClearPlan = new ToolStripButton("Clear plan");
            _btnExportPlan = new ToolStripButton("Export plan (JSON)...");
            _btnAllowUnverified = new ToolStripButton("Allow unverified target connections")
            {
                CheckOnClick = true,
                ToolTipText = "Let items whose target connection could not be health-checked become Ready. Recorded in the execution report."
            };
            _lblPlanSummary = new ToolStripLabel(string.Empty);

            _gridPlan = CreateGrid();
            _txtPlanDetails = CreateDetailsBox();

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(_gridPlan);
            split.Panel2.Controls.Add(_txtPlanDetails);
            split.Panel2.Controls.Add(SectionLabel("Preflight checks for the selected item"));
            _tabRepair.Controls.Add(split);
            _tabRepair.Controls.Add(SubToolStrip(
                _btnPreflight, _btnExecute, new ToolStripSeparator(),
                _btnRemoveItem, _btnClearPlan, _btnExportPlan, new ToolStripSeparator(),
                _btnAllowUnverified, new ToolStripSeparator(), _lblPlanSummary));
            var splitInitialised = false;
            _tabRepair.Enter += (s, e) =>
            {
                if (!splitInitialised)
                {
                    TrySetSplitter(split, 0.55);
                    splitInitialised = true;
                }
            };
        }

        private void BuildExecutionsTab()
        {
            _cboExecutions = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 360 };
            _btnExportExecJson = new ToolStripButton("Export report (JSON)...");
            _btnExportExecCsv = new ToolStripButton("Export report (CSV)...");
            _btnRollback = new ToolStripButton("Create rollback plan") { ToolTipText = "Plan the reverse of the successful items (needs preflight and approval)" };
            _gridExecution = CreateGrid();

            _tabExecutions.Controls.Add(_gridExecution);
            _tabExecutions.Controls.Add(SubToolStrip(
                new ToolStripLabel("Execution:"), _cboExecutions, new ToolStripSeparator(),
                _btnExportExecJson, _btnExportExecCsv, new ToolStripSeparator(), _btnRollback));
        }

        private void BuildCompareTab()
        {
            _btnLoadBaseline = new ToolStripButton("Load baseline snapshot...") { ToolTipText = "A snapshot JSON exported from another environment (for example UAT)" };
            _btnExportDiff = new ToolStripButton("Export differences (CSV)...");
            _lblBaseline = new ToolStripLabel("No baseline loaded. Export a snapshot from the other environment, then load it here.");
            _gridDifferences = CreateGrid();

            _tabCompare.Controls.Add(_gridDifferences);
            _tabCompare.Controls.Add(SubToolStrip(_btnLoadBaseline, _btnExportDiff, new ToolStripSeparator(), _lblBaseline));
        }

        private void WireEvents()
        {
            _btnClose.Click += (s, e) => CloseTool();
            _btnLoadSolutions.Click += (s, e) => ExecuteMethod(LoadEnvironment);
            _btnRunAudit.Click += (s, e) => ExecuteMethod(RunAudit);
            _miSignIn.Click += (s, e) => SignInPlatform();
            _miSignOut.Click += (s, e) => SignOutPlatform(silent: false);
            _btnRepairMode.Click += (s, e) => ToggleRepairMode();
            _btnSettings.Click += (s, e) => EditSettings();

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
            _gridFlows.CellFormatting += (s, e) => ColorCell(_gridFlows, e, "Health");
            _gridFlowConnectors.CellFormatting += (s, e) => ColorConnectorStatus(e);
            _gridReferences.CellFormatting += (s, e) => ColorCell(_gridReferences, e, "Health");
            _gridReferences.SelectionChanged += (s, e) => UpdateRepairCommandState();
            _gridFindings.CellFormatting += (s, e) => ColorCell(_gridFindings, e, "Severity");
            _gridFindings.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                var row = _gridFindings.Rows[e.RowIndex].DataBoundItem as FindingRow;
                if (row != null && row.Finding.WorkflowId.HasValue)
                {
                    GoToFlow(row.Finding.WorkflowId.Value);
                }
            };
            _gridRuns.CellFormatting += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || _gridRuns.Columns[e.ColumnIndex].DataPropertyName != "Status") return;
                var value = e.Value as string;
                var color = value == "Failed" ? StatusBackColor("Failed") : value == "Succeeded" ? StatusBackColor("Succeeded") : Color.Empty;
                if (color != Color.Empty) e.CellStyle.BackColor = color;
            };

            _btnOpenFlow.Click += (s, e) => OpenSelectedFlow();
            _btnLoadRuns.Click += (s, e) => LoadRunHistory();
            _btnPlanTurnOn.Click += (s, e) => PlanFlowState(FlowState.On);
            _btnPlanTurnOff.Click += (s, e) => PlanFlowState(FlowState.Off);
            _btnPlanRebind.Click += (s, e) => PlanRebind();
            _gridReferences.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex >= 0 && _repairMode) PlanRebind();
            };

            _gridPlan.CellFormatting += (s, e) => ColorCell(_gridPlan, e, "Status");
            _gridPlan.SelectionChanged += (s, e) => ShowPlanItemDetails();
            _btnPreflight.Click += (s, e) => ExecuteMethod(RunPreflight);
            _btnExecute.Click += (s, e) => ExecuteMethod(ApproveAndExecute);
            _btnRemoveItem.Click += (s, e) => RemovePlanItem();
            _btnClearPlan.Click += (s, e) => ClearPlan(confirm: true);
            _btnExportPlan.Click += (s, e) => ExportPlan();
            _btnAllowUnverified.CheckedChanged += (s, e) => OnAllowUnverifiedChanged();

            _gridExecution.CellFormatting += (s, e) => ColorCell(_gridExecution, e, "Status");
            _cboExecutions.SelectedIndexChanged += (s, e) => BindSelectedExecution();
            _btnExportExecJson.Click += (s, e) => ExportExecution(json: true);
            _btnExportExecCsv.Click += (s, e) => ExportExecution(json: false);
            _btnRollback.Click += (s, e) => CreateRollbackPlan();

            _gridDifferences.CellFormatting += (s, e) => ColorCell(_gridDifferences, e, "Severity");

            WireDashboard();
            WireBulk();

            // The audit numbers in the header repeat what the dashboard already says; hide them there.
            _tabs.SelectedIndexChanged += (s, e) => UpdateHeaderMetrics();
            UpdateHeaderMetrics();
            _btnLoadBaseline.Click += (s, e) => LoadBaseline();
            _btnExportDiff.Click += (s, e) => ExportDifferences();

            Disposed += (s, e) =>
            {
                _searchDebounce.Dispose();
                foreach (var font in _detailFonts.Values)
                {
                    font.Dispose();
                }
                DisposePlatform();
            };
        }

        private void UpdateHeaderMetrics()
        {
            var show = _tabs.SelectedTab != _tabDashboard;
            foreach (var metric in new[] { _mFlows, _mFlowsWithIssues, _mCritical, _mHigh, _mWarning, _mReferences })
            {
                metric.Visible = show;
            }
        }

        private void ColorConnectorStatus(DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || _gridFlowConnectors.Columns[e.ColumnIndex].DataPropertyName != "Status") return;

            var value = e.Value as string;
            string key;
            switch (value)
            {
                case "Missing reference":
                case "Connection error":
                case "Connection deleted":
                    key = "Critical";
                    break;
                case "No connection":
                case "Connector mismatch":
                case "Reference inactive":
                    key = "High";
                    break;
                case "Not portable":
                    key = "Warning";
                    break;
                case "Connected":
                    key = "Connected";
                    break;
                default:
                    key = "Unknown";
                    break;
            }

            e.CellStyle.BackColor = StatusBackColor(key);
        }

        private static void ColorCell(DataGridView grid, DataGridViewCellFormattingEventArgs e, string propertyName)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (grid.Columns[e.ColumnIndex].DataPropertyName != propertyName) return;

            var color = StatusBackColor(e.Value as string);
            if (color != Color.Empty)
            {
                e.CellStyle.BackColor = color;
                e.CellStyle.SelectionBackColor = ControlPaint.Dark(color, 0.1f);
                e.CellStyle.SelectionForeColor = Color.Black;
            }
        }

        private static ToolStrip SubToolStrip(params ToolStripItem[] items)
        {
            var strip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top, Padding = new Padding(2, 1, 2, 1) };
            strip.Items.AddRange(items);
            return strip;
        }

        private RichTextBox CreateDetailsBox()
        {
            return new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = SystemColors.Window,
                DetectUrls = false,
                WordWrap = true
            };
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
    }
}
