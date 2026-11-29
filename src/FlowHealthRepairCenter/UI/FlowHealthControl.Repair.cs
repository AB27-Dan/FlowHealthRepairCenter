using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;
using FlowHealthRepairCenter.Dataverse;
using FlowHealthRepairCenter.Reporting;
using XrmToolBox.Extensibility;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>
    /// Repair mode: plan -> preflight -> approve -> execute -> verify -> report.
    /// Nothing here runs unless repair mode is on, and execution only touches items that are Ready
    /// and were ticked by the user in the approval dialog.
    /// </summary>
    public partial class FlowHealthControl
    {
        private bool _repairMode;
        private RepairPlan _plan;
        private readonly List<RepairExecutionResult> _executions = new List<RepairExecutionResult>();

        private sealed class ExecutionChoice
        {
            public ExecutionChoice(RepairExecutionResult result)
            {
                Result = result;
            }

            public RepairExecutionResult Result { get; private set; }

            public override string ToString()
            {
                return string.Format(
                    "{0:yyyy-MM-dd HH:mm:ss} UTC - {1} succeeded, {2} failed, {3} uncertain",
                    Result.StartedUtc,
                    Result.Items.Count(i => i.Status == RepairItemStatus.Succeeded),
                    Result.Items.Count(i => i.Status == RepairItemStatus.Failed),
                    Result.Items.Count(i => i.Status == RepairItemStatus.Uncertain));
            }
        }

        #region Mode

        private void ToggleRepairMode()
        {
            if (_repairMode)
            {
                _repairMode = false;
                UpdateModeBadge();
                UpdateCommandState();
                SetStatus("Repair mode off. The plan is kept but cannot be executed.");
                return;
            }

            var answer = MessageBox.Show(
                this,
                "Repair mode lets you plan changes and, after a preflight check and your explicit approval, apply them to:" + Environment.NewLine + Environment.NewLine +
                "  " + EnvironmentDisplayName() + Environment.NewLine + Environment.NewLine +
                "Only two kinds of change are possible: rebinding a connection reference to another connection, and turning flows on or off. " +
                "Every change is verified and written to an execution report." + Environment.NewLine + Environment.NewLine +
                "Turn on repair mode?",
                "Repair mode",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);

            if (answer != DialogResult.Yes)
            {
                return;
            }

            _repairMode = true;
            UpdateModeBadge();
            UpdateCommandState();
            SetStatus("Repair mode on. Plan changes from the Flows or Connection references tab, then run preflight.");
        }

        private void UpdateModeBadge()
        {
            _lblModeBadge.Text = _repairMode ? "REPAIR MODE" : "READ-ONLY";
            _lblModeBadge.BackColor = _repairMode ? Color.FromArgb(176, 42, 55) : Color.FromArgb(0, 102, 204);
            _btnRepairMode.Text = _repairMode ? "Exit repair mode" : "Repair mode";
        }

        private void UpdateRepairCommandState()
        {
            var hasSnapshot = _snapshot != null;
            var hasPlan = _plan != null && _plan.Items.Count > 0;
            var anyReady = hasPlan && _plan.Items.Any(i => i.Status == RepairItemStatus.Ready);

            _btnPlanTurnOn.Visible = _repairMode;
            _btnPlanTurnOff.Visible = _repairMode;
            _btnPlanRebind.Visible = _repairMode;
            _btnPlanTurnOn.Enabled = !_busy && hasSnapshot && _gridFlows.SelectedRows.Count > 0;
            _btnPlanTurnOff.Enabled = _btnPlanTurnOn.Enabled;
            _btnPlanRebind.Enabled = !_busy && hasSnapshot && SelectedReference() != null;

            _btnPreflight.Enabled = !_busy && _repairMode && hasPlan;
            _btnExecute.Enabled = !_busy && _repairMode && anyReady;
            _btnRemoveItem.Enabled = !_busy && hasPlan && SelectedPlanItem() != null;
            _btnClearPlan.Enabled = !_busy && hasPlan;
            _btnExportPlan.Enabled = !_busy && hasPlan;
            _btnAllowUnverified.Enabled = !_busy && _repairMode;

            var execution = SelectedExecution();
            _btnExportExecJson.Enabled = !_busy && execution != null;
            _btnExportExecCsv.Enabled = !_busy && execution != null;
            _btnRollback.Enabled = !_busy && _repairMode && execution != null && execution.Items.Any(i => i.Status == RepairItemStatus.Succeeded);

            _lblPlanSummary.Text = !hasPlan
                ? (_repairMode ? "Plan is empty." : "Turn on repair mode to plan changes.")
                : string.Format(
                    "{0} items: {1} ready, {2} blocked, {3} need manual intervention, {4} not checked",
                    _plan.Items.Count,
                    _plan.Items.Count(i => i.Status == RepairItemStatus.Ready),
                    _plan.Items.Count(i => i.Status == RepairItemStatus.Blocked),
                    _plan.Items.Count(i => i.Status == RepairItemStatus.ManualInterventionRequired),
                    _plan.Items.Count(i => i.Status == RepairItemStatus.Planned));
        }

        #endregion

        #region Planning

        private RepairPlan EnsurePlan()
        {
            if (_plan == null || _snapshot == null || _plan.SnapshotId != _snapshot.SnapshotId)
            {
                _plan = RepairPlanner.CreatePlan(_snapshot);
                _plan.AllowUnverifiedTargets = _btnAllowUnverified.Checked;
            }
            return _plan;
        }

        /// <summary>A new audit makes the previous plan stale: its "before" values may no longer be true.</summary>
        private void OnNewSnapshot()
        {
            if (_plan != null && _plan.Items.Count > 0)
            {
                SetStatus("A new audit was run: the previous repair plan was discarded. Plan again from the new results.");
            }

            _plan = null;
            BindPlan();
        }

        private void PlanRebind()
        {
            var reference = SelectedReference();
            if (!_repairMode || _snapshot == null || reference == null)
            {
                return;
            }

            var candidates = RepairPlanner.GetCandidates(_snapshot, reference, _knownConnections);
            if (candidates.Count == 0)
            {
                MessageBox.Show(
                    this,
                    "No other connection for connector '" + reference.ConnectorName + "' is known." + Environment.NewLine + Environment.NewLine +
                    (IsSignedIn()
                        ? "Create a connection for this connector in Power Automate, then run the audit again."
                        : "Sign in to Power Platform and run the audit again to list available connections."),
                    "Plan rebind",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            var impacted = RepairPlanner.FlowsUsing(_snapshot, reference.LogicalName).ToList();
            using (var dialog = new RebindDialog(reference, candidates, impacted, string.IsNullOrEmpty(_snapshot.SolutionUniqueName)))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedCandidate == null)
                {
                    return;
                }

                RepairPlanner.AddOrReplace(EnsurePlan(), RepairPlanner.PlanRebind(_snapshot, reference, dialog.SelectedCandidate));
            }

            BindPlan();
            _tabs.SelectedTab = _tabRepair;
            SetStatus("Added to the repair plan. Run preflight before approving.");
        }

        private void PlanFlowState(FlowState desired)
        {
            if (!_repairMode || _snapshot == null)
            {
                return;
            }

            var flows = SelectedFlows();
            var added = 0;
            var skipped = new List<string>();
            foreach (var flow in flows)
            {
                if (flow.State == desired)
                {
                    skipped.Add(flow.Name);
                    continue;
                }

                RepairPlanner.AddOrReplace(EnsurePlan(), RepairPlanner.PlanFlowState(_snapshot, flow, desired));
                added++;
            }

            BindPlan();
            if (added > 0)
            {
                _tabs.SelectedTab = _tabRepair;
            }

            SetStatus(string.Format(
                "{0} flow(s) added to the plan.{1}",
                added,
                skipped.Count > 0 ? " Already " + desired + ": " + string.Join(", ", skipped) : string.Empty));
        }

        private void RemovePlanItem()
        {
            var item = SelectedPlanItem();
            if (item == null || _plan == null)
            {
                return;
            }

            _plan.Items.Remove(item);
            BindPlan();
        }

        private void ClearPlan(bool confirm)
        {
            if (_plan == null || _plan.Items.Count == 0)
            {
                return;
            }

            if (confirm && MessageBox.Show(this, "Remove all items from the repair plan?", "Clear plan", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            _plan = null;
            BindPlan();
        }

        private void OnAllowUnverifiedChanged()
        {
            if (_btnAllowUnverified.Checked)
            {
                var answer = MessageBox.Show(
                    this,
                    "Items whose target connection could not be health-checked will be allowed to become Ready." + Environment.NewLine +
                    "If that connection is broken, every flow using the reference will fail." + Environment.NewLine + Environment.NewLine +
                    "This choice is recorded in the execution report. Continue?",
                    "Allow unverified target connections",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);

                if (answer != DialogResult.Yes)
                {
                    _btnAllowUnverified.Checked = false;
                    return;
                }
            }

            if (_plan != null)
            {
                _plan.AllowUnverifiedTargets = _btnAllowUnverified.Checked;
                foreach (var item in _plan.Items.Where(i => i.Status != RepairItemStatus.Succeeded))
                {
                    // The decision depends on this option, so preflight must run again.
                    item.Status = RepairItemStatus.Planned;
                    item.Message = "Run preflight again.";
                }
                BindPlan();
            }
        }

        #endregion

        #region Preflight and execution

        private void RunPreflight()
        {
            var service = Service;
            if (!_repairMode || _plan == null || _plan.Items.Count == 0 || _busy || service == null)
            {
                return;
            }

            var plan = _plan;
            var snapshot = _snapshot;

            SetBusy(true);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Running preflight checks (read-only)...",
                IsCancelable = true,
                Work = (worker, args) => RunWithCancellation(worker, args, token =>
                {
                    RepairPlanner.OrderForExecution(plan, snapshot);
                    RepairPreflight.Run(plan, snapshot, new DataverseRepairGateway(service), token);
                    return plan;
                }),
                PostWorkCallBack = args =>
                {
                    SetBusy(false);
                    if (args.Error != null)
                    {
                        LogError("Preflight failed: {0}", args.Error);
                        MessageBox.Show(this, args.Error.Message, "Preflight failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }

                    BindPlan();
                    SetStatus(args.Cancelled ? "Preflight cancelled." : "Preflight finished. Review the checks, then approve the Ready items.");
                }
            });
        }

        private void ApproveAndExecute()
        {
            if (!_repairMode || _plan == null)
            {
                return;
            }

            ApproveAndRun(_plan, result =>
            {
                BindPlan();
                _tabs.SelectedTab = _tabExecutions;
            });
        }

        /// <summary>
        /// Shared by the repair plan and bulk on/off: approval dialog, execution in a background
        /// worker, logging and the execution history. <paramref name="completed"/> runs on the UI thread
        /// after a finished execution (not after cancellation or an error).
        /// </summary>
        private void ApproveAndRun(RepairPlan plan, Action<RepairExecutionResult> completed)
        {
            var service = Service;
            if (!_repairMode || plan == null || _busy || service == null)
            {
                return;
            }

            var ready = plan.Items.Where(i => i.Status == RepairItemStatus.Ready).ToList();
            var notReady = plan.Items.Where(i => i.Status != RepairItemStatus.Ready).ToList();
            if (ready.Count == 0)
            {
                MessageBox.Show(this, "No item is Ready. Check the preflight results.", "Execute", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            ICollection<Guid> approved;
            using (var dialog = new ApprovalDialog(EnvironmentDisplayName(), ConnectionDetail != null ? ConnectionDetail.WebApplicationUrl : null, ready, plan.AllowUnverifiedTargets, notReady))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
                approved = dialog.ApprovedItemIds;
            }

            if (approved.Count == 0)
            {
                return;
            }

            var identity = new ExecutionIdentity
            {
                UserId = _identity != null ? _identity.UserId : Guid.Empty,
                UserName = _identity != null ? _identity.UserName : null,
                ToolVersion = FlowAuditService.ToolVersion
            };

            LogInfo("Executing {0} approved change(s) on {1}.", approved.Count, EnvironmentDisplayName());

            SetBusy(true);
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Applying approved changes...",
                IsCancelable = true,
                Work = (worker, args) =>
                {
                    // Cancellation stops between items; an item that has started is always verified.
                    RunWithCancellation(worker, args, token => new RepairExecutor(new DataverseRepairGateway(service)).Execute(
                        plan,
                        approved,
                        identity,
                        token,
                        (percent, message) => worker.ReportProgress(percent, message)));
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

                    if (args.Error != null)
                    {
                        LogError("Execution failed: {0}", args.Error);
                        MessageBox.Show(this, args.Error.Message + Environment.NewLine + Environment.NewLine + "Run a new audit to see the current state.", "Execution failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        BindPlan();
                        return;
                    }

                    if (args.Cancelled)
                    {
                        SetStatus("Execution cancelled. Run a new audit to see the current state.");
                        BindPlan();
                        return;
                    }

                    var result = (RepairExecutionResult)args.Result;
                    _executions.Insert(0, result);
                    foreach (var item in result.Items)
                    {
                        LogInfo("Change {0}: {1} {2} -> {3}: {4}", result.ExecutionId, item.ActionType, item.TargetName, item.Status, item.Message);
                    }

                    BindExecutions(result);

                    var succeeded = result.Items.Count(i => i.Status == RepairItemStatus.Succeeded);
                    var problems = result.Items.Count(i => i.Status == RepairItemStatus.Failed || i.Status == RepairItemStatus.Uncertain);
                    SetStatus(string.Format("Execution finished: {0} succeeded, {1} failed or uncertain. The report is on the Executions tab.", succeeded, problems));

                    if (completed != null)
                    {
                        completed(result);
                    }

                    if (problems > 0)
                    {
                        MessageBox.Show(this, problems + " item(s) failed or could not be verified. See the Executions tab.", "Execution", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            });
        }

        private void CreateRollbackPlan()
        {
            var execution = SelectedExecution();
            if (!_repairMode || execution == null || _snapshot == null)
            {
                return;
            }

            var rollback = RepairPlanner.CreateRollbackPlan(execution);
            if (rollback.Items.Count == 0)
            {
                MessageBox.Show(this, "Nothing in this execution can be rolled back.", "Rollback", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (_plan != null && _plan.Items.Count > 0
                && MessageBox.Show(this, "Replace the current repair plan with the rollback plan?", "Rollback", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            rollback.SnapshotId = _snapshot.SnapshotId;
            rollback.AllowUnverifiedTargets = _btnAllowUnverified.Checked;
            _plan = rollback;
            BindPlan();
            _tabs.SelectedTab = _tabRepair;
            SetStatus("Rollback plan created. Run preflight, then approve it like any other plan.");
        }

        #endregion

        #region Binding

        private void BindPlan()
        {
            var selected = SelectedPlanItem();
            var rows = _plan == null
                ? new List<PlanRow>()
                : _plan.Items.Select(i => new PlanRow
                {
                    Item = i,
                    Status = i.Status.ToString(),
                    StatusRank = StatusRank(i.Status),
                    Action = ActionText(i.ActionType),
                    Target = i.TargetName,
                    From = i.BeforeValue,
                    To = i.AfterValue,
                    Impact = i.ImpactedFlows.Count,
                    Message = i.Message
                }).ToList();

            _gridPlan.DataSource = new SortableBindingList<PlanRow>(rows);
            Weights(_gridPlan, new Dictionary<string, float>
            {
                { "Status", 12 }, { "Action", 12 }, { "Target", 20 }, { "From", 16 }, { "To", 16 }, { "Impact", 8 }, { "Message", 30 }
            });

            if (selected != null)
            {
                foreach (DataGridViewRow row in _gridPlan.Rows)
                {
                    var planRow = row.DataBoundItem as PlanRow;
                    if (planRow != null && planRow.Item == selected)
                    {
                        _gridPlan.CurrentCell = row.Cells[0];
                        break;
                    }
                }
            }

            _tabRepair.Text = _plan == null || _plan.Items.Count == 0 ? "Repair plan" : string.Format("Repair plan ({0})", _plan.Items.Count);
            ShowPlanItemDetails();
            UpdateCommandState();
        }

        private void ShowPlanItemDetails()
        {
            _txtPlanDetails.Clear();
            var item = SelectedPlanItem();
            if (item == null)
            {
                UpdateRepairCommandState();
                return;
            }

            AppendLine(_txtPlanDetails, item.Describe(), bold: true, size: 1.1f);
            AppendLine(_txtPlanDetails, "Status: " + item.Status + (string.IsNullOrEmpty(item.Message) ? string.Empty : " - " + item.Message));
            if (item.TargetConnection != null)
            {
                AppendLine(_txtPlanDetails, "Target connection: " + item.TargetConnection);
            }
            if (item.ImpactedFlows.Count > 0)
            {
                AppendLine(_txtPlanDetails, "Flows affected: " + string.Join(", ", item.ImpactedFlows));
            }
            AppendLine(_txtPlanDetails, string.Empty);

            if (item.Checks.Count == 0)
            {
                AppendLine(_txtPlanDetails, "Preflight has not run for this item.", italic: true);
            }

            foreach (var check in item.Checks)
            {
                var color = check.Outcome == CheckOutcome.Passed ? Color.FromArgb(25, 110, 50)
                    : check.Outcome == CheckOutcome.Failed ? Color.FromArgb(160, 20, 30)
                    : check.Outcome == CheckOutcome.Warning ? Color.FromArgb(130, 100, 0)
                    : Color.DimGray;
                AppendLine(_txtPlanDetails, string.Format("[{0}] {1}{2}", check.Outcome, check.Name, check.Required ? string.Empty : " (advisory)"), bold: true, color: color);
                if (!string.IsNullOrEmpty(check.Detail))
                {
                    AppendLine(_txtPlanDetails, "    " + check.Detail);
                }
            }

            UpdateRepairCommandState();
        }

        private void BindExecutions(RepairExecutionResult select)
        {
            _cboExecutions.BeginUpdate();
            _cboExecutions.Items.Clear();
            ExecutionChoice selectedChoice = null;
            foreach (var execution in _executions)
            {
                var choice = new ExecutionChoice(execution);
                _cboExecutions.Items.Add(choice);
                if (execution == select)
                {
                    selectedChoice = choice;
                }
            }
            _cboExecutions.EndUpdate();

            if (selectedChoice != null)
            {
                _cboExecutions.SelectedItem = selectedChoice;
            }
            else if (_cboExecutions.Items.Count > 0)
            {
                _cboExecutions.SelectedIndex = 0;
            }

            _tabExecutions.Text = _executions.Count == 0 ? "Executions" : string.Format("Executions ({0})", _executions.Count);
            BindSelectedExecution();
        }

        private void BindSelectedExecution()
        {
            var execution = SelectedExecution();
            var rows = execution == null
                ? new List<ExecutionRow>()
                : execution.Items.Select(i => new ExecutionRow
                {
                    Status = i.Status.ToString(),
                    StatusRank = StatusRank(i.Status),
                    Action = ActionText(i.ActionType),
                    Target = i.TargetName,
                    Before = i.BeforeValue,
                    Requested = i.RequestedValue,
                    Observed = i.ObservedValue,
                    Message = i.Message,
                    CompletedUtc = i.CompletedUtc
                }).ToList();

            _gridExecution.DataSource = new SortableBindingList<ExecutionRow>(rows);
            Weights(_gridExecution, new Dictionary<string, float>
            {
                { "Status", 10 }, { "Action", 12 }, { "Target", 18 }, { "Before", 14 }, { "Requested", 14 }, { "Observed", 14 }, { "Message", 30 }, { "CompletedUtc", 12 }
            });
            UpdateRepairCommandState();
        }

        private void ExportPlan()
        {
            if (_plan == null)
            {
                return;
            }

            ExportWith("JSON file (*.json)|*.json",
                string.Format("FHRC_plan_{0}_{1:yyyyMMdd_HHmm}.json", SafeFileName(_plan.EnvironmentName), DateTime.UtcNow),
                p => ReportExporter.WritePlanJson(_plan, p));
        }

        private void ExportExecution(bool json)
        {
            var execution = SelectedExecution();
            if (execution == null)
            {
                return;
            }

            var name = string.Format("FHRC_execution_{0}_{1:yyyyMMdd_HHmmss}", SafeFileName(execution.EnvironmentName), execution.StartedUtc);
            if (json)
            {
                ExportWith("JSON file (*.json)|*.json", name + ".json", p => ReportExporter.WriteExecutionJson(execution, p));
            }
            else
            {
                ExportWith("CSV file (*.csv)|*.csv", name + ".csv", p => ReportExporter.WriteExecutionCsv(execution, p));
            }
        }

        private void ClearRepairState()
        {
            // Plans and execution history belong to one environment.
            _plan = null;
            _executions.Clear();
            if (_repairMode)
            {
                _repairMode = false;
                UpdateModeBadge();
            }

            BindPlan();
            BindExecutions(null);
        }

        private RepairItem SelectedPlanItem()
        {
            if (_gridPlan.CurrentRow == null) return null;
            var row = _gridPlan.CurrentRow.DataBoundItem as PlanRow;
            return row != null ? row.Item : null;
        }

        private RepairExecutionResult SelectedExecution()
        {
            var choice = _cboExecutions.SelectedItem as ExecutionChoice;
            return choice != null ? choice.Result : null;
        }

        private static string ActionText(RepairActionType action)
        {
            switch (action)
            {
                case RepairActionType.RebindConnectionReference: return "Rebind reference";
                case RepairActionType.TurnFlowOn: return "Turn flow on";
                default: return "Turn flow off";
            }
        }

        private static int StatusRank(RepairItemStatus status)
        {
            switch (status)
            {
                case RepairItemStatus.Failed:
                case RepairItemStatus.Blocked: return 6;
                case RepairItemStatus.Uncertain: return 5;
                case RepairItemStatus.ManualInterventionRequired: return 4;
                case RepairItemStatus.Planned: return 3;
                case RepairItemStatus.Ready: return 2;
                case RepairItemStatus.Skipped: return 1;
                default: return 0;
            }
        }

        #endregion
    }
}
