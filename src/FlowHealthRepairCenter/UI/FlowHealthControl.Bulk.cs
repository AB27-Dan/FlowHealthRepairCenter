using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;
using FlowHealthRepairCenter.Dataverse;
using XrmToolBox.Extensibility;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>
    /// Bulk on/off: pick a solution, tick flows, turn them on or off. Uses the same safe pipeline as
    /// the repair plan (preflight against live data, explicit approval, one-at-a-time execution with
    /// verification, execution report) and orders child flows correctly.
    /// </summary>
    public partial class FlowHealthControl
    {
        private ToolStripComboBox _cboBulkSolution;
        private ToolStripButton _btnBulkLoad;
        private ToolStripTextBox _txtBulkFilter;
        private ToolStripButton _btnBulkSelectVisible;
        private ToolStripButton _btnBulkSelectNone;
        private ToolStripButton _btnBulkTurnOn;
        private ToolStripButton _btnBulkTurnOff;
        private ToolStripLabel _lblBulkSummary;
        private DataGridView _gridBulk;

        private AuditSnapshot _bulkSnapshot;
        private List<BulkRow> _bulkRows = new List<BulkRow>();

        private void BuildBulkTab()
        {
            _cboBulkSolution = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 300, ToolTipText = "Solution whose flows you want to turn on or off" };
            _cboBulkSolution.Items.Add(AllFlowsItem);
            _cboBulkSolution.SelectedIndex = 0;
            _btnBulkLoad = new ToolStripButton("Load flows") { Font = new Font(Font, FontStyle.Bold) };
            _txtBulkFilter = new ToolStripTextBox { AutoSize = false, Width = 170, ToolTipText = "Show only flows whose name contains this text (for example DEPRECATED)" };
            _btnBulkSelectVisible = new ToolStripButton("Tick shown") { ToolTipText = "Tick every flow currently shown (after filtering)" };
            _btnBulkSelectNone = new ToolStripButton("Untick all");
            _btnBulkTurnOn = new ToolStripButton("Turn ON ticked...") { ToolTipText = "Preflight, approve and turn on the ticked flows (child flows first)" };
            _btnBulkTurnOff = new ToolStripButton("Turn OFF ticked...") { ToolTipText = "Preflight, approve and turn off the ticked flows (parent flows first)" };
            _lblBulkSummary = new ToolStripLabel("Choose a solution and click Load flows.");

            _gridBulk = CreateGrid();
            _gridBulk.MultiSelect = true;
            _gridBulk.ReadOnly = false;
            _gridBulk.EditMode = DataGridViewEditMode.EditOnEnter;

            _tabBulk.Controls.Add(_gridBulk);
            _tabBulk.Controls.Add(SubToolStrip(
                new ToolStripLabel("Filter:"), _txtBulkFilter, _btnBulkSelectVisible, _btnBulkSelectNone, new ToolStripSeparator(),
                _btnBulkTurnOn, _btnBulkTurnOff, new ToolStripSeparator(), _lblBulkSummary));
            _tabBulk.Controls.Add(SubToolStrip(new ToolStripLabel("Solution:"), _cboBulkSolution, _btnBulkLoad));
        }

        private void WireBulk()
        {
            _btnBulkLoad.Click += (s, e) => ExecuteMethod(LoadBulk);
            _txtBulkFilter.TextChanged += (s, e) => BindBulk();
            _btnBulkSelectVisible.Click += (s, e) => SetBulkSelection(VisibleBulkRows(), true);
            _btnBulkSelectNone.Click += (s, e) => SetBulkSelection(_bulkRows, false);
            _btnBulkTurnOn.Click += (s, e) => ExecuteMethod(() => BulkChange(FlowState.On));
            _btnBulkTurnOff.Click += (s, e) => ExecuteMethod(() => BulkChange(FlowState.Off));
            _gridBulk.CellFormatting += (s, e) =>
            {
                ColorCell(_gridBulk, e, "Health");
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && _gridBulk.Columns[e.ColumnIndex].DataPropertyName == "State")
                {
                    var color = "On".Equals(e.Value) ? StatusBackColor("Succeeded") : "Suspended".Equals(e.Value) ? StatusBackColor("Warning") : Color.Empty;
                    if (color != Color.Empty) e.CellStyle.BackColor = color;
                }
            };

            // Commit checkbox clicks immediately so the count is always current.
            _gridBulk.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_gridBulk.IsCurrentCellDirty) _gridBulk.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _gridBulk.CellValueChanged += (s, e) => UpdateBulkSummary();
            _gridBulk.KeyDown += (s, e) =>
            {
                // Space ticks/unticks every selected row.
                if (e.KeyCode != Keys.Space || _gridBulk.SelectedRows.Count < 2) return;
                var rows = _gridBulk.SelectedRows.Cast<DataGridViewRow>().Select(r => r.DataBoundItem as BulkRow).Where(r => r != null).ToList();
                SetBulkSelection(rows, !rows.All(r => r.Selected));
                e.Handled = true;
            };
        }

        private void BindBulkSolutions(IReadOnlyList<SolutionSummary> solutions)
        {
            var previous = _cboBulkSolution.SelectedItem as SolutionSummary;
            _cboBulkSolution.BeginUpdate();
            _cboBulkSolution.Items.Clear();
            _cboBulkSolution.Items.Add(AllFlowsItem);
            foreach (var solution in solutions)
            {
                _cboBulkSolution.Items.Add(solution);
            }
            _cboBulkSolution.EndUpdate();

            var restore = previous != null ? solutions.FirstOrDefault(s => s.Id == previous.Id) : null;
            _cboBulkSolution.SelectedItem = (object)restore ?? AllFlowsItem;
        }

        private void LoadBulk()
        {
            var service = Service;
            if (service == null || _busy)
            {
                return;
            }

            var solution = _cboBulkSolution.SelectedItem as SolutionSummary;
            var healthSource = CreateHealthSource();
            var adminScope = _settings.UseAdminScope;
            var environmentName = EnvironmentDisplayName();
            var environmentUrl = ConnectionDetail != null ? ConnectionDetail.WebApplicationUrl : null;
            var environmentIdOverride = _settings.EnvironmentIdOverride;

            SetBusy(true);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Loading flows of the solution (read-only)...",
                IsCancelable = true,
                Work = (worker, args) => RunWithCancellation(worker, args, token =>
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
                    return new FlowAuditService(service).Run(request, token, (p, m) => worker.ReportProgress(Math.Max(0, Math.Min(100, p)), m));
                }),
                ProgressChanged = args =>
                {
                    var message = args.UserState as string;
                    if (!string.IsNullOrEmpty(message)) SetWorkingMessage(message);
                },
                PostWorkCallBack = args =>
                {
                    SetBusy(false);
                    if (args.Cancelled) return;
                    if (args.Error != null)
                    {
                        LogError("Loading flows failed: {0}", args.Error);
                        MessageBox.Show(this, args.Error.Message, "Bulk on/off", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    var previouslySelected = new HashSet<Guid>(_bulkRows.Where(r => r.Selected).Select(r => r.Flow.WorkflowId));
                    _bulkSnapshot = (AuditSnapshot)args.Result;
                    BuildBulkRows(previouslySelected);
                    BindBulk();
                }
            });
        }

        private void BuildBulkRows(ISet<Guid> keepSelected)
        {
            var names = _bulkSnapshot.Flows.GroupBy(f => f.WorkflowId).ToDictionary(g => g.Key, g => g.First().Name);
            var worst = _bulkSnapshot.Findings
                .Where(f => f.WorkflowId.HasValue && f.Severity > Severity.Info)
                .GroupBy(f => f.WorkflowId.Value)
                .ToDictionary(g => g.Key, g => g.Max(f => f.Severity));

            _bulkRows = _bulkSnapshot.Flows.Select(flow =>
            {
                Severity severity;
                var hasFinding = worst.TryGetValue(flow.WorkflowId, out severity);
                var callers = _bulkSnapshot.Flows.Where(f => f.ChildFlowIds.Contains(flow.WorkflowId)).Select(f => f.Name).ToList();
                return new BulkRow
                {
                    Flow = flow,
                    Selected = keepSelected != null && keepSelected.Contains(flow.WorkflowId),
                    Name = flow.Name,
                    State = flow.State.ToString(),
                    Health = hasFinding ? severity.ToString() : "No findings",
                    HealthRank = hasFinding ? (int)severity + 1 : 0,
                    Managed = flow.IsManaged ? "Yes" : "No",
                    ChildFlows = string.Join(", ", flow.ChildFlowIds.Select(id => names.ContainsKey(id) ? names[id] : "(outside this solution)")),
                    CalledBy = string.Join(", ", callers),
                    ModifiedOn = flow.ModifiedOn.HasValue ? flow.ModifiedOn.Value.ToLocalTime() : (DateTime?)null
                };
            })
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        }

        private List<BulkRow> VisibleBulkRows()
        {
            var filter = (_txtBulkFilter.Text ?? string.Empty).Trim();
            return string.IsNullOrEmpty(filter)
                ? _bulkRows
                : _bulkRows.Where(r => r.Name != null && r.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        private void BindBulk()
        {
            _gridBulk.DataSource = new SortableBindingList<BulkRow>(VisibleBulkRows());
            foreach (DataGridViewColumn column in _gridBulk.Columns)
            {
                column.ReadOnly = column.DataPropertyName != "Selected";
            }
            Weights(_gridBulk, new Dictionary<string, float>
            {
                { "Selected", 5 }, { "Name", 32 }, { "State", 8 }, { "Health", 9 }, { "Managed", 7 },
                { "ChildFlows", 16 }, { "CalledBy", 13 }, { "ModifiedOn", 10 }
            });

            _tabBulk.Text = _bulkRows.Count == 0 ? "Bulk on/off" : string.Format("Bulk on/off ({0})", _bulkRows.Count);
            UpdateBulkSummary();
        }

        private void SetBulkSelection(IEnumerable<BulkRow> rows, bool selected)
        {
            foreach (var row in rows)
            {
                row.Selected = selected;
            }
            _gridBulk.Refresh();
            UpdateBulkSummary();
        }

        private void UpdateBulkSummary()
        {
            if (_bulkSnapshot == null)
            {
                _lblBulkSummary.Text = "Choose a solution and click Load flows.";
                UpdateBulkCommandState();
                return;
            }

            var ticked = _bulkRows.Where(r => r.Selected).ToList();
            _lblBulkSummary.Text = string.Format(
                "{0} of {1} ticked ({2} on, {3} off, {4} suspended) | {5}",
                ticked.Count,
                _bulkRows.Count,
                ticked.Count(r => r.Flow.State == FlowState.On),
                ticked.Count(r => r.Flow.State == FlowState.Off),
                ticked.Count(r => r.Flow.State == FlowState.Suspended),
                _bulkSnapshot.ScopeDescription);
            UpdateBulkCommandState();
        }

        private void UpdateBulkCommandState()
        {
            if (_btnBulkLoad == null)
            {
                return;
            }

            var anyTicked = _bulkRows.Any(r => r.Selected);
            _btnBulkLoad.Enabled = !_busy;
            _cboBulkSolution.Enabled = !_busy;
            _btnBulkTurnOn.Enabled = !_busy && anyTicked;
            _btnBulkTurnOff.Enabled = !_busy && anyTicked;
            _btnBulkSelectVisible.Enabled = !_busy && _bulkRows.Count > 0;
            _btnBulkSelectNone.Enabled = !_busy && anyTicked;
        }

        private void BulkChange(FlowState desired)
        {
            var service = Service;
            if (_bulkSnapshot == null || _busy || service == null)
            {
                return;
            }

            var ticked = _bulkRows.Where(r => r.Selected).Select(r => r.Flow).ToList();
            var toChange = ticked.Where(f => f.State != desired).ToList();
            if (toChange.Count == 0)
            {
                MessageBox.Show(this, "All ticked flows are already " + desired + ".", "Bulk on/off", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!_repairMode)
            {
                ToggleRepairMode();
                if (!_repairMode)
                {
                    return;
                }
            }

            var plan = RepairPlanner.CreatePlan(_bulkSnapshot);
            foreach (var flow in toChange)
            {
                plan.Items.Add(RepairPlanner.PlanFlowState(_bulkSnapshot, flow, desired));
            }
            RepairPlanner.OrderForExecution(plan, _bulkSnapshot);

            var snapshot = _bulkSnapshot;
            var alreadyInState = ticked.Count - toChange.Count;

            SetBusy(true);
            WorkAsync(new WorkAsyncInfo
            {
                Message = string.Format("Preflight for turning {0} {1} flow(s) (read-only)...", desired.ToString().ToLowerInvariant(), toChange.Count),
                IsCancelable = true,
                Work = (worker, args) => RunWithCancellation(worker, args, token =>
                {
                    RepairPreflight.Run(plan, snapshot, new DataverseRepairGateway(service), token);
                    return plan;
                }),
                PostWorkCallBack = args =>
                {
                    SetBusy(false);
                    if (args.Cancelled) return;
                    if (args.Error != null)
                    {
                        LogError("Bulk preflight failed: {0}", args.Error);
                        MessageBox.Show(this, args.Error.Message, "Bulk on/off", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    if (alreadyInState > 0)
                    {
                        SetStatus(alreadyInState + " ticked flow(s) were already " + desired + " and were left out.");
                    }

                    ApproveAndRun(plan, result =>
                    {
                        _tabs.SelectedTab = _tabExecutions;
                        LoadBulk();
                    });
                }
            });
        }

        private void ClearBulk()
        {
            _bulkSnapshot = null;
            _bulkRows = new List<BulkRow>();
            if (_gridBulk != null)
            {
                _gridBulk.DataSource = null;
                _tabBulk.Text = "Bulk on/off";
                UpdateBulkSummary();
            }
        }
    }
}
