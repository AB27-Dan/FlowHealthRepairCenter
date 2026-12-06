using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;
using FlowHealthRepairCenter.Core.Dashboard;
using FlowHealthRepairCenter.Core.Models;
using Label = System.Windows.Forms.Label;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>
    /// Health dashboard, built to be read in a few seconds:
    /// 1. one verdict line ("3 flows need attention"),
    /// 2. four numbers,
    /// 3. the list of flows that need attention, in plain language with what to do,
    /// 4. two small charts (runs over time, flows with most failures).
    /// Status colors always come with a word or icon, never color alone.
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
        private readonly VerdictBanner _banner;

        private readonly StatTile _tileSuccess;
        private readonly StatTile _tileFailed;
        private readonly StatTile _tileAttention;
        private readonly StatTile _tileFlows;

        private readonly RadioButton _optAttention;
        private readonly RadioButton _optFailures;
        private readonly ListView _list;
        private readonly RichTextBox _details;

        private readonly Chart _runsChart;
        private readonly Chart _failingChart;

        private DashboardData _data;
        private AuditSnapshot _audit;
        private List<AttentionItem> _attention = new List<AttentionItem>();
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
            _btnRefresh = new ToolStripButton("Refresh") { Font = new Font(Font, FontStyle.Bold) };
            _lblSource = new ToolStripLabel(string.Empty) { ForeColor = TextSecondary };
            var strip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top, Padding = new Padding(6, 3, 6, 3), BackColor = Surface, RenderMode = ToolStripRenderMode.System };
            strip.Items.AddRange(new ToolStripItem[] { new ToolStripLabel("Period:"), _cboPeriod, _btnRefresh, new ToolStripSeparator(), _lblSource });

            _lblNotice = new Label
            {
                Dock = DockStyle.Top,
                Height = 0,
                Padding = new Padding(12, 6, 12, 6),
                ForeColor = TextPrimary,
                BackColor = ColorTranslator.FromHtml("#fff6dc"),
                Visible = false
            };

            _banner = new VerdictBanner { Dock = DockStyle.Top, Height = 64 };

            // ---- Four numbers, one row
            var tiles = new TableLayoutPanel { Dock = DockStyle.Top, Height = 112, ColumnCount = 4, RowCount = 1, Padding = new Padding(8, 4, 8, 4), BackColor = Surface };
            for (var i = 0; i < 4; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            tiles.Controls.Add(_tileAttention = new StatTile("Flows that need attention") { Dock = DockStyle.Fill, Cursor = Cursors.Hand }, 0, 0);
            tiles.Controls.Add(_tileFailed = new StatTile("Failed runs") { Dock = DockStyle.Fill, Cursor = Cursors.Hand }, 1, 0);
            tiles.Controls.Add(_tileSuccess = new StatTile("Run success rate") { Dock = DockStyle.Fill }, 2, 0);
            tiles.Controls.Add(_tileFlows = new StatTile("Flows switched on") { Dock = DockStyle.Fill }, 3, 0);

            // ---- Left: what needs attention
            _optAttention = new RadioButton { Text = "Needs attention", AutoSize = true, Checked = true, Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 4, 0), Padding = new Padding(6, 2, 6, 2) };
            _optFailures = new RadioButton { Text = "Recent failures", AutoSize = true, Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 4, 0), Padding = new Padding(6, 2, 6, 2) };
            foreach (var option in new[] { _optAttention, _optFailures })
            {
                option.FlatAppearance.CheckedBackColor = ColorTranslator.FromHtml("#dbeafb");
                option.FlatAppearance.BorderColor = NeutralLight;
            }
            var switcher = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(0, 2, 0, 4), BackColor = Surface };
            switcher.Controls.Add(_optAttention);
            switcher.Controls.Add(_optFailures);
            switcher.Controls.Add(new Label { Text = "Double-click a row to open it.", AutoSize = true, ForeColor = TextSecondary, Margin = new Padding(10, 7, 0, 0) });

            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                BorderStyle = BorderStyle.FixedSingle,
                ShowItemToolTips = true
            };

            _details = new RichTextBox
            {
                Dock = DockStyle.Bottom,
                Height = 118,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = ColorTranslator.FromHtml("#f7f7f7"),
                DetectUrls = false
            };

            var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 6, 8), BackColor = Surface };
            left.Controls.Add(_list);
            left.Controls.Add(_details);
            left.Controls.Add(switcher);

            // ---- Right: two small charts
            _runsChart = CreateChart("Runs over time");
            _failingChart = CreateChart("Flows with most failures");
            _failingChart.Legends[0].Enabled = false;
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Surface, Padding = new Padding(0, 0, 8, 8) };
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            right.Controls.Add(_runsChart, 0, 0);
            right.Controls.Add(_failingChart, 0, 1);

            var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Surface };
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            main.Controls.Add(left, 0, 0);
            main.Controls.Add(right, 1, 0);

            // Last added docks first (outermost): toolbar, notice, verdict, tiles, then the rest.
            Controls.Add(main);
            Controls.Add(tiles);
            Controls.Add(_banner);
            Controls.Add(_lblNotice);
            Controls.Add(strip);

            _btnRefresh.Click += (s, e) => Raise(RefreshRequested);
            _cboPeriod.SelectedIndexChanged += (s, e) =>
            {
                if (!_suppressEvents) Raise(RefreshRequested);
            };
            _optAttention.CheckedChanged += (s, e) => BindList();
            _tileAttention.Click += (s, e) => { _optAttention.Checked = true; _list.Focus(); };
            _tileFailed.Click += (s, e) => { _optFailures.Checked = true; _list.Focus(); };
            _list.SelectedIndexChanged += (s, e) => ShowDetails();
            _list.DoubleClick += (s, e) => OpenSelected();
            _list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) OpenSelected();
            };
            _failingChart.MouseClick += OnFailingChartClick;
            _failingChart.MouseMove += (s, e) =>
            {
                var hit = _failingChart.HitTest(e.X, e.Y);
                _failingChart.Cursor = hit.ChartElementType == ChartElementType.DataPoint ? Cursors.Hand : Cursors.Default;
            };
            Resize += (s, e) => SizeColumns();

            ShowEmpty("Connect to an environment to see the health dashboard.");
        }

        public event EventHandler RefreshRequested;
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
                    if (period.Days != value) continue;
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

        /// <summary>Attention items currently shown.</summary>
        public IReadOnlyList<AttentionItem> Attention
        {
            get { return _attention; }
        }

        public void SetBusy(bool busy)
        {
            _btnRefresh.Enabled = !busy;
            _cboPeriod.Enabled = !busy;
        }

        public void ShowEmpty(string message)
        {
            _data = null;
            _attention = new List<AttentionItem>();
            _banner.Set(TileStatus.None, message, string.Empty);
            foreach (var tile in new[] { _tileSuccess, _tileFailed, _tileAttention, _tileFlows })
            {
                tile.Set("-", string.Empty, TileStatus.None, string.Empty);
            }

            _runsChart.Series.Clear();
            _failingChart.Series.Clear();
            SetEmptyText(_runsChart, string.Empty);
            SetEmptyText(_failingChart, string.Empty);
            _list.Items.Clear();
            _details.Clear();
            _lblSource.Text = string.Empty;
            SetNotice(null);
        }

        public void Bind(DashboardData data)
        {
            _data = data;
            SetNotice(!data.RunsAvailable || data.Truncated ? data.RunSourceNote : null);
            _lblSource.Text = string.Format(
                "{0}  ·  {1}  ·  runs from {2}  ·  updated {3:HH:mm}",
                data.ScopeDescription,
                ((Period)_cboPeriod.SelectedItem).Text.ToLowerInvariant(),
                data.RunSource,
                data.RefreshedUtc.ToLocalTime());
            _lblSource.ToolTipText = string.IsNullOrEmpty(data.SilentCheckNote)
                ? data.RunSourceNote
                : data.RunSourceNote + Environment.NewLine + data.SilentCheckNote;

            BindRunsChart(data);
            BindFailingChart(data);
            Rebuild();
        }

        /// <summary>The last audit of the same scope, or null. Adds connection problems to the attention list.</summary>
        public void BindAudit(AuditSnapshot snapshot)
        {
            _audit = snapshot;
            if (_data != null)
            {
                Rebuild();
            }
        }

        private void Rebuild()
        {
            _attention = AttentionBuilder.Build(_data, _audit);
            BindVerdictAndTiles();
            BindList();
        }

        private void BindVerdictAndTiles()
        {
            var data = _data;
            var urgent = _attention.Count(a => a.Level >= AttentionLevel.High);
            var review = _attention.Count - urgent;
            var period = ((Period)_cboPeriod.SelectedItem).Text.ToLowerInvariant();

            var auditHint = _audit == null
                ? "Connections were not checked: run an audit (signed in to Power Platform) to include them."
                : _audit.ConnectionHealthChecked ? "Includes connection checks from the audit at " + _audit.CapturedOnUtc.ToLocalTime().ToString("HH:mm") + "."
                : "Includes the audit at " + _audit.CapturedOnUtc.ToLocalTime().ToString("HH:mm") + "; sign in to Power Platform to also test connections.";
            if (_audit != null && !_audit.TriggerRegistrationsChecked)
            {
                auditHint += " Trigger registrations weren't checked (needs System Administrator).";
            }

            if (urgent > 0)
            {
                _banner.Set(TileStatus.Critical,
                    string.Format("{0} flow{1} need{2} attention now", urgent, urgent == 1 ? string.Empty : "s", urgent == 1 ? "s" : string.Empty),
                    (review > 0 ? string.Format("{0} more to review. ", review) : string.Empty) + auditHint);
            }
            else if (review > 0)
            {
                _banner.Set(TileStatus.Warning,
                    string.Format("Nothing urgent - {0} flow{1} to review", review, review == 1 ? string.Empty : "s"),
                    auditHint);
            }
            else
            {
                _banner.Set(TileStatus.Good,
                    data.RunsAvailable
                        ? string.Format("All flows healthy - no failed runs in the {0}", period)
                        : "No problems found in flow states",
                    auditHint);
            }

            _tileAttention.Set(
                _attention.Count.ToString("N0"),
                urgent > 0 ? string.Format("{0} urgent · {1} to review", urgent, review) : review > 0 ? review + " to review" : "nothing to do",
                urgent > 0 ? TileStatus.Critical : review > 0 ? TileStatus.Warning : TileStatus.Good,
                urgent > 0 ? "Act now" : review > 0 ? "Review" : "All good");

            if (!data.RunsAvailable)
            {
                _tileFailed.Set("-", "run history not available", TileStatus.None, "No data");
                _tileSuccess.Set("-", "run history not available", TileStatus.None, "No data");
            }
            else
            {
                _tileFailed.Set(
                    data.Failed.ToString("N0") + (data.Truncated ? "+" : string.Empty),
                    data.Failed > 0 ? string.Format("in {0} flow(s) · {1}", data.FlowsWithFailures, period) : period,
                    data.Failed > 0 ? TileStatus.Critical : TileStatus.Good,
                    data.Failed > 0 ? "Failures" : "None");

                var rate = data.SuccessRate;
                _tileSuccess.Set(
                    rate.HasValue ? rate.Value.ToString("P1") : "-",
                    string.Format("{0:N0} runs finished · {1}", data.Succeeded + data.Failed, period),
                    !rate.HasValue ? TileStatus.None : rate.Value >= 0.95 ? TileStatus.Good : rate.Value >= 0.8 ? TileStatus.Warning : TileStatus.Critical,
                    !rate.HasValue ? "No runs" : rate.Value >= 0.95 ? "Healthy" : rate.Value >= 0.8 ? "Degraded" : "Unhealthy");
            }

            _tileFlows.Set(
                string.Format("{0:N0} of {1:N0}", data.FlowsOn, data.FlowsTotal),
                string.Format("{0:N0} off · {1:N0} suspended", data.FlowsOff, data.FlowsSuspended),
                data.FlowsSuspended > 0 ? TileStatus.Critical : TileStatus.Info,
                data.FlowsSuspended > 0 ? "Suspended" : "States");
        }

        private void BindList()
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            _list.Columns.Clear();
            _optAttention.Text = string.Format("Needs attention ({0})", _attention.Count);
            _optFailures.Text = string.Format("Recent failures ({0})", _data != null ? _data.RecentFailures.Count : 0);

            if (_optAttention.Checked)
            {
                _list.Columns.Add("Status", 100);
                _list.Columns.Add("Flow", 240);
                _list.Columns.Add("Problem", 240);
                _list.Columns.Add("What to do", 420);

                foreach (var item in _attention)
                {
                    var row = new ListViewItem(LevelText(item.Level))
                    {
                        Tag = item,
                        BackColor = Tint(LevelColor(item.Level)),
                        ToolTipText = item.Explanation
                    };
                    row.SubItems.Add(item.FlowName);
                    row.SubItems.Add(item.Problem + (item.OtherProblems.Count > 0 ? string.Format(" (+{0})", item.OtherProblems.Count) : string.Empty));
                    row.SubItems.Add(item.WhatToDo);
                    _list.Items.Add(row);
                }

                if (_attention.Count == 0 && _data != null)
                {
                    var none = new ListViewItem("✔ All good") { ForeColor = TextSecondary };
                    none.SubItems.Add("No flow needs attention.");
                    _list.Items.Add(none);
                }
            }
            else
            {
                _list.Columns.Add("When", 120);
                _list.Columns.Add("Flow", 240);
                _list.Columns.Add("Problem", 200);
                _list.Columns.Add("Error", 440);

                if (_data != null)
                {
                    foreach (var failure in _data.RecentFailures)
                    {
                        var explained = ErrorCatalog.Explain(failure.ErrorCode, failure.ErrorMessage);
                        var row = new ListViewItem(failure.StartUtc.HasValue ? failure.StartUtc.Value.ToLocalTime().ToString("g") : "-")
                        {
                            Tag = failure,
                            ToolTipText = explained.Detail
                        };
                        row.SubItems.Add(failure.FlowName);
                        row.SubItems.Add(explained.Title);
                        row.SubItems.Add(explained.Detail ?? "(no error details)");
                        _list.Items.Add(row);
                    }

                    if (_data.RecentFailures.Count == 0)
                    {
                        _list.Items.Add(new ListViewItem(_data.RunsAvailable ? "No failed runs in this period." : "Run history is not available.") { ForeColor = TextSecondary });
                    }
                }
            }

            _list.EndUpdate();
            SizeColumns();

            if (_list.Items.Count > 0 && _list.Items[0].Tag != null)
            {
                _list.Items[0].Selected = true;
            }
            ShowDetails();
        }

        private void ShowDetails()
        {
            _details.Clear();
            var selected = _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag : null;

            var item = selected as AttentionItem;
            if (item != null)
            {
                Append(LevelText(item.Level) + "  " + item.FlowName + " - " + item.Problem, true, LevelColor(item.Level));
                Append(item.Explanation, false, TextPrimary);
                Append("What to do: " + item.WhatToDo, true, TextPrimary);
                if (!string.IsNullOrEmpty(item.Evidence)) Append(item.Evidence, false, TextSecondary);
                if (item.OtherProblems.Count > 0) Append("Also: " + string.Join("; ", item.OtherProblems), false, TextSecondary);
                return;
            }

            var failure = selected as RunFailure;
            if (failure != null)
            {
                var explained = ErrorCatalog.Explain(failure.ErrorCode, failure.ErrorMessage);
                Append(failure.FlowName + " - " + explained.Title, true, Critical);
                Append(explained.Explanation, false, TextPrimary);
                Append("What to do: " + explained.WhatToDo, true, TextPrimary);
                if (!string.IsNullOrEmpty(explained.Detail)) Append(explained.Detail, false, TextSecondary);
                return;
            }

            Append(_optAttention.Checked ? "Select a flow to see what is wrong and how to fix it." : "Select a failure to see what it means.", false, TextSecondary);
        }

        private void OpenSelected()
        {
            var selected = _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag : null;
            var item = selected as AttentionItem;
            if (item != null && FlowRequested != null)
            {
                FlowRequested(this, item.WorkflowId);
                return;
            }

            var failure = selected as RunFailure;
            if (failure != null && RunRequested != null)
            {
                RunRequested(this, failure);
            }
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
            area.AxisX.Interval = data.HourlyBuckets ? 4 : (data.Days.Count > 14 ? 3 : 1);

            // Two series only (succeeded / failed); cancelled and other runs are in the tooltip.
            var ok = StackSeries("Succeeded", Good);
            var failed = StackSeries("Failed", Critical);
            foreach (var day in data.Days)
            {
                var label = day.Day.ToString(data.HourlyBuckets ? "ddd HH:00" : "ddd dd MMM");
                var tooltip = string.Format("{0}\nSucceeded: {1:N0}\nFailed: {2:N0}\nCancelled/other: {3:N0}", label, day.Succeeded, day.Failed, day.Cancelled + day.Other);
                ok.Points.Add(new DataPoint(day.Day.ToOADate(), day.Succeeded) { ToolTip = tooltip });
                failed.Points.Add(new DataPoint(day.Day.ToOADate(), day.Failed) { ToolTip = tooltip });
            }
            _runsChart.Series.Add(ok);
            _runsChart.Series.Add(failed);
        }

        private static Series StackSeries(string name, Color color)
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
            return series;
        }

        private void BindFailingChart(DashboardData data)
        {
            _failingChart.Series.Clear();
            if (!data.RunsAvailable)
            {
                SetEmptyText(_failingChart, "Run history is not available.");
                return;
            }

            var top = data.PerFlow.Where(f => f.Failed > 0).Take(6).Reverse().ToList();
            if (top.Count == 0)
            {
                SetEmptyText(_failingChart, "✔ No failed runs in this period.");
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
                var index = series.Points.AddXY(Shorten(flow.FlowName, 34), flow.Failed);
                var point = series.Points[index];
                point.Tag = flow.WorkflowId;
                var explained = ErrorCatalog.Explain(flow.LastErrorCode, flow.LastErrorMessage);
                point.ToolTip = string.Format("{0}\n{1:N0} failed of {2:N0} runs\nLast problem: {3}\nClick to open", flow.FlowName, flow.Failed, flow.Runs, explained.Title);
            }

            _failingChart.Series.Add(series);
            var area = _failingChart.ChartAreas[0];
            area.AxisX.Interval = 1;
            area.AxisY.MajorGrid.Enabled = false;
            area.AxisY.LabelStyle.Enabled = false;
            area.AxisY.MajorTickMark.Enabled = false;
            area.AxisY.LineColor = Color.Transparent;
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

        private void SizeColumns()
        {
            if (_list.Columns.Count < 4) return;
            var width = Math.Max(400, _list.ClientSize.Width - 4);
            _list.Columns[0].Width = 110;
            _list.Columns[1].Width = (int)(width * 0.26);
            _list.Columns[2].Width = (int)(width * 0.24);
            _list.Columns[3].Width = Math.Max(120, width - 110 - _list.Columns[1].Width - _list.Columns[2].Width);
        }

        private void Append(string text, bool bold, Color color)
        {
            _details.SelectionStart = _details.TextLength;
            _details.SelectionFont = bold ? BoldFont : Font;
            _details.SelectionColor = color;
            _details.AppendText((text ?? string.Empty) + Environment.NewLine);
        }

        private Font _boldFont;

        private Font BoldFont
        {
            get { return _boldFont ?? (_boldFont = new Font(Font, FontStyle.Bold)); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _boldFont != null) _boldFont.Dispose();
            base.Dispose(disposing);
        }

        internal static string LevelText(AttentionLevel level)
        {
            switch (level)
            {
                case AttentionLevel.Critical: return "✖ Critical";
                case AttentionLevel.High: return "▲ High";
                case AttentionLevel.Warning: return "⚠ Warning";
                default: return "ℹ Review";
            }
        }

        internal static Color LevelColor(AttentionLevel level)
        {
            switch (level)
            {
                case AttentionLevel.Critical: return Critical;
                case AttentionLevel.High: return Serious;
                case AttentionLevel.Warning: return Warning;
                default: return Neutral;
            }
        }

        private static Color Tint(Color color)
        {
            // 16% of the status color on white, so text stays fully readable.
            return Color.FromArgb(
                255 - (int)((255 - color.R) * 0.16),
                255 - (int)((255 - color.G) * 0.16),
                255 - (int)((255 - color.B) * 0.16));
        }

        private void SetNotice(string message)
        {
            _lblNotice.Text = message ?? string.Empty;
            _lblNotice.Visible = !string.IsNullOrEmpty(message);
            _lblNotice.Height = _lblNotice.Visible
                ? TextRenderer.MeasureText(_lblNotice.Text, _lblNotice.Font, new Size(Math.Max(300, Width - 30), 0), TextFormatFlags.WordBreak).Height + 14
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

    /// <summary>The one-line verdict at the top of the dashboard.</summary>
    public sealed class VerdictBanner : Control
    {
        private TileStatus _status = TileStatus.None;
        private string _headline = string.Empty;
        private string _detail = string.Empty;

        public VerdictBanner()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Color.White;
        }

        public void Set(TileStatus status, string headline, string detail)
        {
            _status = status;
            _headline = headline ?? string.Empty;
            _detail = detail ?? string.Empty;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var color = StatTile.AccentColor(_status);
            var back = Color.FromArgb(255 - (int)((255 - color.R) * 0.12), 255 - (int)((255 - color.G) * 0.12), 255 - (int)((255 - color.B) * 0.12));
            var box = new Rectangle(12, 6, Width - 24, Height - 10);

            using (var brush = new SolidBrush(_status == TileStatus.None ? ColorTranslator.FromHtml("#f4f4f4") : back))
            {
                g.FillRectangle(brush, box);
            }
            using (var bar = new SolidBrush(color))
            {
                g.FillRectangle(bar, box.X, box.Y, 6, box.Height);
            }

            var font = Font ?? SystemFonts.MessageBoxFont;
            using (var headlineFont = new Font(font.FontFamily, font.Size + 5f, FontStyle.Bold))
            using (var detailFont = new Font(font.FontFamily, font.Size, FontStyle.Regular))
            {
                var glyph = _status == TileStatus.None ? string.Empty : StatTile.StatusGlyph(_status) + "  ";
                TextRenderer.DrawText(g, glyph + _headline, headlineFont, new Rectangle(box.X + 18, box.Y + 4, box.Width - 24, 30), DashboardView.TextPrimary, TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
                TextRenderer.DrawText(g, _detail, detailFont, new Rectangle(box.X + 18, box.Y + 32, box.Width - 24, box.Height - 34), DashboardView.TextSecondary, TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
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

        internal static string StatusGlyph(TileStatus status)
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

        internal static Color AccentColor(TileStatus status)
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
