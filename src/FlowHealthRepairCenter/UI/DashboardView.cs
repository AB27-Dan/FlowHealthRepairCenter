using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;
using FlowHealthRepairCenter.Core.Models;
using Label = System.Windows.Forms.Label;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>
    /// Health dashboard: headline tiles, runs over time, top failing flows, flow states and audit
    /// health, and a feed of recent failures. Colors follow a fixed status palette and are always
    /// paired with a text label, so meaning never depends on color alone.
    /// </summary>
    public sealed class DashboardView : UserControl
    {
        // Status palette (fixed, never reused for series identity).
        internal static readonly Color Good = ColorTranslator.FromHtml("#0aac23");
        internal static readonly Color Warning = ColorTranslator.FromHtml("#fbb315");
        internal static readonly Color Serious = ColorTranslator.FromHtml("#f18a59");
        internal static readonly Color Critical = ColorTranslator.FromHtml("#dc3c3d");
        internal static readonly Color Neutral = ColorTranslator.FromHtml("#9c9c9c");
        internal static readonly Color NeutralLight = ColorTranslator.FromHtml("#cfcfcf");
        internal static readonly Color TextPrimary = ColorTranslator.FromHtml("#191919");
        internal static readonly Color TextSecondary = ColorTranslator.FromHtml("#666666");
        internal static readonly Color Grid = ColorTranslator.FromHtml("#e6e6e6");
        internal static readonly Color Surface = Color.White;

        private readonly ToolStripComboBox _cboPeriod;
        private readonly ToolStripButton _btnRefresh;
        private readonly ToolStripLabel _lblSource;
        private readonly Label _lblNotice;

        private readonly StatTile _tileSuccess;
        private readonly StatTile _tileFailed;
        private readonly StatTile _tileRuns;
        private readonly StatTile _tileFlows;
        private readonly StatTile _tileFindings;
        private readonly StatTile _tileConnections;

        private readonly Chart _runsChart;
        private readonly Chart _failingChart;
        private readonly Chart _statesChart;
        private readonly Chart _auditChart;
        private readonly ListView _failures;

        private DashboardData _data;
        private bool _suppressEvents;

        public DashboardView()
        {
            BackColor = Surface;
            Font = SystemFonts.MessageBoxFont;
            DoubleBuffered = true;

            // ---- Toolbar
            _cboPeriod = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 130 };
            _cboPeriod.Items.AddRange(new object[] { new Period("Last 24 hours", 1), new Period("Last 7 days", 7), new Period("Last 14 days", 14), new Period("Last 28 days", 28) });
            _cboPeriod.SelectedIndex = 1;
            _btnRefresh = new ToolStripButton("Refresh dashboard") { Font = new Font(Font, FontStyle.Bold) };
            _lblSource = new ToolStripLabel(string.Empty) { ForeColor = TextSecondary };
            var strip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top, Padding = new Padding(4, 2, 4, 2), BackColor = Surface };
            strip.Items.AddRange(new ToolStripItem[] { new ToolStripLabel("Period:"), _cboPeriod, _btnRefresh, new ToolStripSeparator(), _lblSource });

            _lblNotice = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = 0,
                Padding = new Padding(10, 6, 10, 6),
                ForeColor = TextPrimary,
                BackColor = ColorTranslator.FromHtml("#fff6dc"),
                Visible = false
            };

            // ---- Tiles
            var tiles = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Padding = new Padding(6, 6, 6, 0), BackColor = Surface };
            tiles.Controls.Add(_tileSuccess = new StatTile("Run success rate"));
            tiles.Controls.Add(_tileFailed = new StatTile("Failed runs"));
            tiles.Controls.Add(_tileRuns = new StatTile("Total runs"));
            tiles.Controls.Add(_tileFlows = new StatTile("Flows on"));
            tiles.Controls.Add(_tileFindings = new StatTile("Audit findings"));
            tiles.Controls.Add(_tileConnections = new StatTile("Connections"));
            _tileFindings.Cursor = Cursors.Hand;
            _tileFailed.Cursor = Cursors.Hand;

            // ---- Charts
            _runsChart = CreateChart("Runs over time");
            _failingChart = CreateChart("Top failing flows (click a bar to open the flow)");
            _failingChart.Legends[0].Enabled = false;
            _statesChart = CreateChart("Flow states");
            _auditChart = CreateChart("Flow health (last audit)");

            _failures = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                BorderStyle = BorderStyle.None,
                ShowItemToolTips = true
            };
            _failures.Columns.Add("When", 120);
            _failures.Columns.Add("Flow", 230);
            _failures.Columns.Add("Error", 520);

            var failuresPanel = Card("Recent failures (double-click to open the run in Power Automate)", _failures);

            var stateStack = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Surface };
            stateStack.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            stateStack.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            stateStack.Controls.Add(_statesChart, 0, 0);
            stateStack.Controls.Add(_auditChart, 0, 1);

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = Surface, Padding = new Padding(4) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
            grid.Controls.Add(tiles, 0, 0);
            grid.SetColumnSpan(tiles, 2);
            grid.Controls.Add(_runsChart, 0, 1);
            grid.Controls.Add(_failingChart, 1, 1);
            grid.Controls.Add(failuresPanel, 0, 2);
            grid.Controls.Add(stateStack, 1, 2);

            Controls.Add(grid);
            Controls.Add(_lblNotice);
            Controls.Add(strip);

            _btnRefresh.Click += (s, e) => Raise(RefreshRequested);
            _cboPeriod.SelectedIndexChanged += (s, e) =>
            {
                if (!_suppressEvents) Raise(RefreshRequested);
            };
            _tileFindings.Click += (s, e) => Raise(FindingsRequested);
            _tileFailed.Click += (s, e) => _failures.Focus();
            _failingChart.MouseClick += OnFailingChartClick;
            _failingChart.MouseMove += (s, e) =>
            {
                var hit = _failingChart.HitTest(e.X, e.Y);
                _failingChart.Cursor = hit.ChartElementType == ChartElementType.DataPoint ? Cursors.Hand : Cursors.Default;
            };
            _failures.DoubleClick += (s, e) =>
            {
                var failure = _failures.SelectedItems.Count > 0 ? _failures.SelectedItems[0].Tag as RunFailure : null;
                if (failure != null && RunRequested != null) RunRequested(this, failure);
            };

            ShowEmpty("Connect to an environment to see the health dashboard.");
        }

        public event EventHandler RefreshRequested;
        public event EventHandler FindingsRequested;
        public event EventHandler<Guid> FlowRequested;
        public event EventHandler<RunFailure> RunRequested;

        public int PeriodDays
        {
            get
            {
                var period = _cboPeriod.SelectedItem as Period;
                return period != null ? period.Days : 7;
            }
            set
            {
                foreach (Period period in _cboPeriod.Items)
                {
                    if (period.Days == value)
                    {
                        _suppressEvents = true;
                        try
                        {
                            _cboPeriod.SelectedItem = period;
                        }
                        finally
                        {
                            _suppressEvents = false;
                        }
                        return;
                    }
                }
            }
        }

        public void SetBusy(bool busy)
        {
            _btnRefresh.Enabled = !busy;
            _cboPeriod.Enabled = !busy;
        }

        public void ShowEmpty(string message)
        {
            _data = null;
            foreach (var tile in new[] { _tileSuccess, _tileFailed, _tileRuns, _tileFlows, _tileFindings, _tileConnections })
            {
                tile.Set("-", string.Empty, TileStatus.None, string.Empty);
            }

            foreach (var chart in new[] { _runsChart, _failingChart, _statesChart, _auditChart })
            {
                chart.Series.Clear();
                SetEmptyText(chart, string.Empty);
            }

            _failures.Items.Clear();
            _lblSource.Text = string.Empty;
            SetNotice(message);
        }

        /// <summary>Shows run statistics and flow states. Audit tiles are set by <see cref="BindAudit"/>.</summary>
        public void Bind(DashboardData data)
        {
            _data = data;
            SetNotice(data.RunsAvailable ? (data.Truncated ? data.RunSourceNote : null) : data.RunSourceNote);

            _lblSource.Text = string.Format(
                "{0} | {1} | runs from {2} | refreshed {3:HH:mm}",
                data.ScopeDescription,
                ((Period)_cboPeriod.SelectedItem).Text,
                data.RunSource,
                data.RefreshedUtc.ToLocalTime());
            _lblSource.ToolTipText = data.RunSourceNote;

            BindRunTiles(data);
            BindRunsChart(data);
            BindFailingChart(data);
            BindStatesChart(data);
            BindFailures(data);
        }

        /// <summary>Audit-based tiles and chart. Pass null when no audit has run for this scope.</summary>
        public void BindAudit(AuditSnapshot snapshot)
        {
            if (snapshot == null)
            {
                _tileFindings.Set("-", "Run audit to check definitions and connections", TileStatus.None, "Not audited");
                _tileConnections.Set("-", "Run audit (signed in) to check connections", TileStatus.None, "Not checked");
                _auditChart.Series.Clear();
                SetEmptyText(_auditChart, "Run an audit to see the health of flow definitions and connections.");
                return;
            }

            var critical = snapshot.Findings.Count(f => f.Severity == Severity.Critical);
            var high = snapshot.Findings.Count(f => f.Severity == Severity.High);
            var warnings = snapshot.Findings.Count(f => f.Severity == Severity.Warning);
            _tileFindings.Set(
                (critical + high).ToString("N0"),
                string.Format("critical {0} · high {1} · warnings {2} · audited {3:HH:mm}", critical, high, warnings, snapshot.CapturedOnUtc.ToLocalTime()),
                critical > 0 ? TileStatus.Critical : high > 0 ? TileStatus.Serious : warnings > 0 ? TileStatus.Warning : TileStatus.Good,
                critical > 0 ? "Critical" : high > 0 ? "High" : warnings > 0 ? "Warnings" : "Healthy");

            if (snapshot.ConnectionHealthChecked)
            {
                var used = new HashSet<string>(snapshot.Flows.SelectMany(f => f.References).Where(r => r.Kind == ReferenceUsageKind.ConnectionReference).Select(r => r.ConnectionReferenceLogicalName), StringComparer.OrdinalIgnoreCase);
                var refs = snapshot.ConnectionReferences.Where(r => r.IsBound && used.Contains(r.LogicalName ?? string.Empty)).ToList();
                var broken = refs.Count(r => r.HealthState == ConnectionHealthState.Error || r.HealthState == ConnectionHealthState.NotFound);
                var unknown = refs.Count(r => r.HealthState == ConnectionHealthState.NotVisible || r.HealthState == ConnectionHealthState.NotChecked);
                _tileConnections.Set(
                    broken.ToString("N0"),
                    string.Format("broken of {0} in use · {1} not visible", refs.Count, unknown),
                    broken > 0 ? TileStatus.Critical : unknown > 0 ? TileStatus.Warning : TileStatus.Good,
                    broken > 0 ? "Broken" : unknown > 0 ? "Partly verified" : "All connected");
            }
            else
            {
                _tileConnections.Set("-", "Sign in to Power Platform and re-run the audit", TileStatus.None, "Not checked");
            }

            // Worst finding per flow, as one segmented bar.
            var worst = snapshot.Flows.Select(f =>
            {
                var findings = snapshot.Findings.Where(x => x.WorkflowId == f.WorkflowId && x.Severity > Severity.Info).ToList();
                return findings.Count == 0 ? (Severity?)null : findings.Max(x => x.Severity);
            }).ToList();

            _auditChart.Series.Clear();
            SetEmptyText(_auditChart, string.Empty);
            AddSegment(_auditChart, "Critical", worst.Count(w => w == Severity.Critical), Critical);
            AddSegment(_auditChart, "High", worst.Count(w => w == Severity.High), Serious);
            AddSegment(_auditChart, "Warning", worst.Count(w => w == Severity.Warning), Warning);
            AddSegment(_auditChart, "Unknown", worst.Count(w => w == Severity.Unknown), Neutral);
            AddSegment(_auditChart, "No issues", worst.Count(w => !w.HasValue), Good);
            FinishSegments(_auditChart, snapshot.Flows.Count + " flows by worst finding");
        }

        private void BindRunTiles(DashboardData data)
        {
            if (!data.RunsAvailable)
            {
                _tileSuccess.Set("-", "run history not available", TileStatus.None, "No data");
                _tileFailed.Set("-", string.Empty, TileStatus.None, "No data");
                _tileRuns.Set("-", string.Empty, TileStatus.None, "No data");
            }
            else
            {
                var rate = data.SuccessRate;
                var finished = data.Succeeded + data.Failed;
                _tileSuccess.Set(
                    rate.HasValue ? rate.Value.ToString("P1") : "-",
                    string.Format("of {0:N0} finished runs", finished),
                    !rate.HasValue ? TileStatus.None : rate.Value >= 0.95 ? TileStatus.Good : rate.Value >= 0.8 ? TileStatus.Warning : TileStatus.Critical,
                    !rate.HasValue ? "No finished runs" : rate.Value >= 0.95 ? "Healthy" : rate.Value >= 0.8 ? "Degraded" : "Unhealthy");

                _tileFailed.Set(
                    data.Failed.ToString("N0") + (data.Truncated ? "+" : string.Empty),
                    string.Format("in {0} flow(s)", data.FlowsWithFailures),
                    data.Failed > 0 ? TileStatus.Critical : TileStatus.Good,
                    data.Failed > 0 ? "Failures" : "No failures");

                _tileRuns.Set(
                    data.TotalRuns.ToString("N0") + (data.Truncated ? "+" : string.Empty),
                    string.Format("succeeded {0:N0} · cancelled {1:N0} · running/other {2:N0}", data.Succeeded, data.Cancelled, data.Other),
                    TileStatus.Info,
                    data.RunSource);
            }

            _tileFlows.Set(
                string.Format("{0:N0} / {1:N0}", data.FlowsOn, data.FlowsTotal),
                string.Format("off {0:N0} · suspended {1:N0}", data.FlowsOff, data.FlowsSuspended),
                data.FlowsSuspended > 0 ? TileStatus.Warning : TileStatus.Info,
                data.FlowsSuspended > 0 ? "Suspended flows" : "Flow states");
        }

        private void BindRunsChart(DashboardData data)
        {
            _runsChart.Series.Clear();
            if (!data.RunsAvailable)
            {
                SetEmptyText(_runsChart, "Run history is not available.");
                return;
            }

            SetEmptyText(_runsChart, data.TotalRuns == 0 ? "No runs in this period." : string.Empty);
            var area = _runsChart.ChartAreas[0];
            area.AxisX.LabelStyle.Format = data.HourlyBuckets ? "HH:mm" : "dd MMM";
            area.AxisX.IntervalType = data.HourlyBuckets ? DateTimeIntervalType.Hours : DateTimeIntervalType.Days;
            area.AxisX.Interval = data.HourlyBuckets ? 3 : (data.Days.Count > 14 ? 2 : 1);

            var series = new[]
            {
                StackSeries("Succeeded", Good, d => d.Succeeded),
                StackSeries("Failed", Critical, d => d.Failed),
                StackSeries("Cancelled", Neutral, d => d.Cancelled)
            }.ToList();
            if (data.Other > 0)
            {
                series.Add(StackSeries("Running/other", NeutralLight, d => d.Other));
            }

            foreach (var s in series)
            {
                foreach (var day in data.Days)
                {
                    var value = s.Item2(day);
                    var point = new DataPoint(day.Day.ToOADate(), value)
                    {
                        ToolTip = string.Format("{0}: {1:N0} {2}", day.Day.ToString(data.HourlyBuckets ? "dd MMM HH:00" : "ddd dd MMM"), value, s.Item1.Name.ToLowerInvariant())
                    };
                    s.Item1.Points.Add(point);
                }
                _runsChart.Series.Add(s.Item1);
            }
        }

        private Tuple<Series, Func<DailyRunCount, int>> StackSeries(string name, Color color, Func<DailyRunCount, int> value)
        {
            var series = new Series(name)
            {
                ChartType = SeriesChartType.StackedColumn,
                XValueType = ChartValueType.DateTime,
                Color = color,
                BorderColor = Surface,
                BorderWidth = 2,
                Legend = "legend"
            };
            series["PointWidth"] = "0.7";
            return Tuple.Create(series, value);
        }

        private void BindFailingChart(DashboardData data)
        {
            _failingChart.Series.Clear();
            var top = data.PerFlow.Where(f => f.Failed > 0).Take(10).Reverse().ToList();
            if (!data.RunsAvailable)
            {
                SetEmptyText(_failingChart, "Run history is not available.");
                return;
            }

            if (top.Count == 0)
            {
                SetEmptyText(_failingChart, "No failed runs in this period.");
                return;
            }

            SetEmptyText(_failingChart, string.Empty);
            var series = new Series("Failed runs")
            {
                ChartType = SeriesChartType.Bar,
                Color = Critical,
                BorderColor = Surface,
                BorderWidth = 2,
                IsValueShownAsLabel = true,
                LabelForeColor = TextPrimary,
                IsVisibleInLegend = false
            };
            series["PointWidth"] = "0.6";

            foreach (var flow in top)
            {
                var index = series.Points.AddXY(Shorten(flow.FlowName, 42), flow.Failed);
                var point = series.Points[index];
                point.Tag = flow.WorkflowId;
                point.ToolTip = string.Format(
                    "{0}\n{1:N0} failed of {2:N0} runs\nLast failure: {3}\n{4}",
                    flow.FlowName,
                    flow.Failed,
                    flow.Runs,
                    flow.LastFailureUtc.HasValue ? flow.LastFailureUtc.Value.ToLocalTime().ToString("g") : "-",
                    Shorten(string.IsNullOrEmpty(flow.LastErrorCode) ? flow.LastErrorMessage : flow.LastErrorCode + ": " + flow.LastErrorMessage, 160));
            }

            _failingChart.Series.Add(series);
            _failingChart.ChartAreas[0].AxisX.Interval = 1;
        }

        private void BindStatesChart(DashboardData data)
        {
            _statesChart.Series.Clear();
            SetEmptyText(_statesChart, data.FlowsTotal == 0 ? "No cloud flows in this scope." : string.Empty);
            AddSegment(_statesChart, "On", data.FlowsOn, Good);
            AddSegment(_statesChart, "Suspended", data.FlowsSuspended, Warning);
            AddSegment(_statesChart, "Off", data.FlowsOff, Neutral);
            FinishSegments(_statesChart, data.FlowsTotal + " cloud flows");
        }

        private void BindFailures(DashboardData data)
        {
            _failures.BeginUpdate();
            _failures.Items.Clear();
            foreach (var failure in data.RecentFailures)
            {
                var error = string.IsNullOrEmpty(failure.ErrorCode) ? failure.ErrorMessage : failure.ErrorCode + ": " + failure.ErrorMessage;
                var item = new ListViewItem(failure.StartUtc.HasValue ? failure.StartUtc.Value.ToLocalTime().ToString("g") : "-")
                {
                    Tag = failure,
                    ToolTipText = error
                };
                item.SubItems.Add(failure.FlowName);
                item.SubItems.Add(error ?? "(no error details)");
                _failures.Items.Add(item);
            }

            if (data.RecentFailures.Count == 0)
            {
                _failures.Items.Add(new ListViewItem(data.RunsAvailable ? "No failed runs in this period." : "Run history is not available.") { ForeColor = TextSecondary });
            }
            _failures.EndUpdate();
        }

        private void OnFailingChartClick(object sender, MouseEventArgs e)
        {
            var hit = _failingChart.HitTest(e.X, e.Y);
            var point = hit.ChartElementType == ChartElementType.DataPoint ? hit.Object as DataPoint : null;
            if (point != null && point.Tag is Guid && FlowRequested != null)
            {
                FlowRequested(this, (Guid)point.Tag);
            }
        }

        private static void AddSegment(Chart chart, string name, int value, Color color)
        {
            if (value <= 0)
            {
                return;
            }

            var series = new Series(name)
            {
                ChartType = SeriesChartType.StackedBar,
                Color = color,
                BorderColor = Surface,
                BorderWidth = 2,
                Legend = "legend",
                LegendText = string.Format("{0} ({1:N0})", name, value),
                IsValueShownAsLabel = true,
                LabelForeColor = TextPrimary
            };
            series["PointWidth"] = "0.55";
            var index = series.Points.AddXY(string.Empty, value);
            series.Points[index].ToolTip = string.Format("{0}: {1:N0}", name, value);
            chart.Series.Add(series);
        }

        private static void FinishSegments(Chart chart, string caption)
        {
            var area = chart.ChartAreas[0];
            area.AxisX.LabelStyle.Enabled = false;
            area.AxisX.MajorTickMark.Enabled = false;
            area.AxisY.Title = caption;
            area.AxisY.TitleForeColor = TextSecondary;
        }

        private void SetNotice(string message)
        {
            _lblNotice.Text = message ?? string.Empty;
            _lblNotice.Visible = !string.IsNullOrEmpty(message);
            _lblNotice.Height = _lblNotice.Visible
                ? TextRenderer.MeasureText(_lblNotice.Text, _lblNotice.Font, new Size(Math.Max(300, Width - 20), 0), TextFormatFlags.WordBreak).Height + 14
                : 0;
        }

        private static void SetEmptyText(Chart chart, string text)
        {
            var title = chart.Titles.FindByName("empty");
            title.Text = text;
            title.Visible = !string.IsNullOrEmpty(text);
        }

        private Chart CreateChart(string title)
        {
            var chart = new Chart { Dock = DockStyle.Fill, BackColor = Surface, Margin = new Padding(4) };
            chart.Titles.Add(new Title(title, Docking.Top, new Font(Font.FontFamily, Font.Size + 1.5f, FontStyle.Bold), TextPrimary) { Alignment = ContentAlignment.TopLeft });
            chart.Titles.Add(new Title(string.Empty, Docking.Top, Font, TextSecondary) { Name = "empty", Visible = false, Alignment = ContentAlignment.MiddleCenter });

            var area = new ChartArea("main") { BackColor = Surface };
            foreach (var axis in new[] { area.AxisX, area.AxisY })
            {
                axis.LineColor = NeutralLight;
                axis.MajorGrid.LineColor = Grid;
                axis.MajorTickMark.LineColor = NeutralLight;
                axis.LabelStyle.ForeColor = TextSecondary;
                axis.LabelStyle.Font = Font;
            }
            area.AxisX.MajorGrid.Enabled = false;
            chart.ChartAreas.Add(area);

            chart.Legends.Add(new Legend("legend")
            {
                Docking = Docking.Top,
                Alignment = StringAlignment.Near,
                BackColor = Surface,
                ForeColor = TextPrimary,
                Font = Font
            });
            return chart;
        }

        private Panel Card(string title, Control body)
        {
            var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6), BackColor = Surface, Margin = new Padding(4) };
            panel.Controls.Add(body);
            panel.Controls.Add(new Label
            {
                Text = title,
                Dock = DockStyle.Top,
                Height = 26,
                Font = new Font(Font.FontFamily, Font.Size + 1.5f, FontStyle.Bold),
                ForeColor = TextPrimary
            });
            return panel;
        }

        private static string Shorten(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.Length <= max ? value : value.Substring(0, max - 1) + "…";
        }

        private void Raise(EventHandler handler)
        {
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private sealed class Period
        {
            public Period(string text, int days)
            {
                Text = text;
                Days = days;
            }

            public string Text { get; private set; }
            public int Days { get; private set; }

            public override string ToString()
            {
                return Text;
            }
        }
    }

    public enum TileStatus
    {
        None,
        Info,
        Good,
        Warning,
        Serious,
        Critical
    }

    /// <summary>Headline number with a caption and a status pill (color + icon + word).</summary>
    public sealed class StatTile : Control
    {
        private readonly string _title;
        private string _value = "-";
        private string _caption = string.Empty;
        private string _statusText = string.Empty;
        private TileStatus _status = TileStatus.None;
        private readonly ToolTip _tip = new ToolTip();

        public StatTile(string title)
        {
            _title = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Size = new Size(250, 104);
            Margin = new Padding(4);
            BackColor = Color.White;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }

        public void Set(string value, string caption, TileStatus status, string statusText)
        {
            _value = value ?? "-";
            _caption = caption ?? string.Empty;
            _status = status;
            _statusText = statusText ?? string.Empty;
            _tip.SetToolTip(this, _title + ": " + _value + (string.IsNullOrEmpty(_caption) ? string.Empty : " - " + _caption) + (string.IsNullOrEmpty(_statusText) ? string.Empty : " (" + _statusText + ")"));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var border = new Pen(ColorTranslator.FromHtml("#e0e0e0")))
            using (var path = Rounded(bounds, 6))
            {
                g.FillPath(Brushes.White, path);
                g.DrawPath(border, path);
            }

            var accent = AccentColor(_status);
            using (var brush = new SolidBrush(accent))
            {
                g.FillRectangle(brush, 0, 6, 4, Height - 12);
            }

            var font = Font ?? SystemFonts.MessageBoxFont;
            using (var titleFont = new Font(font.FontFamily, font.Size, FontStyle.Regular))
            using (var valueFont = new Font(font.FontFamily, font.Size + 11f, FontStyle.Bold))
            using (var captionFont = new Font(font.FontFamily, font.Size - 0.5f, FontStyle.Regular))
            using (var pillFont = new Font(font.FontFamily, font.Size - 0.5f, FontStyle.Bold))
            {
                TextRenderer.DrawText(g, _title, titleFont, new Point(14, 8), DashboardView.TextSecondary);
                TextRenderer.DrawText(g, _value, valueFont, new Point(12, 26), DashboardView.TextPrimary);
                TextRenderer.DrawText(g, _caption, captionFont, new Rectangle(14, Height - 26, Width - 20, 20), DashboardView.TextSecondary, TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

                if (_status != TileStatus.None && !string.IsNullOrEmpty(_statusText))
                {
                    var text = StatusGlyph(_status) + " " + _statusText;
                    var size = TextRenderer.MeasureText(text, pillFont);
                    var pill = new Rectangle(Width - size.Width - 18, 8, size.Width + 10, size.Height + 4);
                    using (var pillBrush = new SolidBrush(Color.FromArgb(38, accent)))
                    using (var pillPath = Rounded(pill, pill.Height / 2))
                    {
                        g.FillPath(pillBrush, pillPath);
                    }
                    TextRenderer.DrawText(g, text, pillFont, new Point(pill.X + 5, pill.Y + 2), DashboardView.TextPrimary);
                }
            }
        }

        private static string StatusGlyph(TileStatus status)
        {
            switch (status)
            {
                case TileStatus.Good: return "✔";
                case TileStatus.Warning:
                case TileStatus.Serious: return "⚠";
                case TileStatus.Critical: return "✖";
                default: return "ℹ";
            }
        }

        private static Color AccentColor(TileStatus status)
        {
            switch (status)
            {
                case TileStatus.Good: return DashboardView.Good;
                case TileStatus.Warning: return DashboardView.Warning;
                case TileStatus.Serious: return DashboardView.Serious;
                case TileStatus.Critical: return DashboardView.Critical;
                case TileStatus.Info: return ColorTranslator.FromHtml("#257de0");
                default: return DashboardView.NeutralLight;
            }
        }

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            var d = Math.Max(1, radius * 2);
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
