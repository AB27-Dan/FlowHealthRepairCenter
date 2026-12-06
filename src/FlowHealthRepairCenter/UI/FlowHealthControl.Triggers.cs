using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Models;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>
    /// Triggers tab: Dataverse trigger registrations (callbackregistration) and who owns them.
    /// Read-only. Shows flows that are On but can't be started (FLOW-ISSUES section 6).
    /// </summary>
    public partial class FlowHealthControl
    {
        private TabPage _tabTriggers;
        private DataGridView _gridTriggers;
        private ToolStripComboBox _cboTriggerOwner;
        private ToolStripLabel _lblTriggers;
        private ToolStripButton _btnTriggerOpenFlow;
        private ToolStripButton _btnTriggerCopyQuery;
        private RichTextBox _txtTriggerDetails;
        private List<TriggerRow> _triggerRows = new List<TriggerRow>();

        private const string AllOwners = "(all owners)";

        private void BuildTriggersTab()
        {
            _gridTriggers = CreateGrid();
            _gridTriggers.CellFormatting += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || _gridTriggers.Columns[e.ColumnIndex].DataPropertyName != "Severity") return;
                var value = e.Value as string;
                var color = StatusBackColor(value == "OK" ? "Connected" : value);
                if (color != Color.Empty)
                {
                    e.CellStyle.BackColor = color;
                    e.CellStyle.SelectionBackColor = ControlPaint.Dark(color, 0.1f);
                    e.CellStyle.SelectionForeColor = Color.Black;
                }
            };
            _gridTriggers.SelectionChanged += (s, e) => ShowTriggerDetails();

            _cboTriggerOwner = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, ToolTipText = "Show the trigger registrations of one account (for example someone who left)" };
            _cboTriggerOwner.SelectedIndexChanged += (s, e) => ApplyTriggerFilter();
            _btnTriggerOpenFlow = new ToolStripButton("Open flow in Power Automate");
            _btnTriggerOpenFlow.Click += (s, e) => OpenSelectedTriggerFlow();
            _btnTriggerCopyQuery = new ToolStripButton("Copy query") { ToolTipText = "Copy the Web API query that lists this account's trigger registrations" };
            _btnTriggerCopyQuery.Click += (s, e) => CopyTriggerQuery();
            _lblTriggers = new ToolStripLabel("Run an audit to read trigger registrations.");

            _txtTriggerDetails = CreateDetailsBox();

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(_gridTriggers);
            split.Panel2.Controls.Add(_txtTriggerDetails);
            split.Panel2.Controls.Add(SectionLabel("What this means and how to fix it"));

            _tabTriggers.Controls.Add(split);
            _tabTriggers.Controls.Add(SubToolStrip(new ToolStripLabel("Owner:"), _cboTriggerOwner, new ToolStripSeparator(), _btnTriggerOpenFlow, _btnTriggerCopyQuery, new ToolStripSeparator(), _lblTriggers));
            split.SplitterDistance = Math.Max(120, split.Height * 3 / 5);
        }

        private void BindTriggers()
        {
            _triggerRows = BuildTriggerRows(_snapshot);

            var owners = _triggerRows
                .Where(r => !string.IsNullOrEmpty(r.Owner))
                .GroupBy(r => r.Owner, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Max(r => r.SeverityRank))
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Key)
                .ToList();

            var previous = _cboTriggerOwner.SelectedItem as string;
            _cboTriggerOwner.Items.Clear();
            _cboTriggerOwner.Items.Add(AllOwners);
            foreach (var owner in owners) _cboTriggerOwner.Items.Add(owner);
            _cboTriggerOwner.SelectedItem = previous != null && _cboTriggerOwner.Items.Contains(previous) ? previous : AllOwners;
            ApplyTriggerFilter();
        }

        private void ApplyTriggerFilter()
        {
            if (_snapshot == null)
            {
                _gridTriggers.DataSource = null;
                return;
            }

            var owner = _cboTriggerOwner.SelectedItem as string;
            var rows = _triggerRows
                .Where(r => owner == null || owner == AllOwners || string.Equals(r.Owner, owner, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.SeverityRank)
                .ThenBy(r => r.Flow, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _gridTriggers.DataSource = new SortableBindingList<TriggerRow>(rows);
            Weights(_gridTriggers, new Dictionary<string, float>
            {
                { "Severity", 8 }, { "Problem", 20 }, { "Flow", 24 }, { "FlowState", 7 }, { "Table", 11 }, { "Event", 12 },
                { "Scope", 9 }, { "Owner", 15 }, { "OwnerState", 13 }, { "Registered", 10 }
            });

            var problems = _triggerRows.Count(r => r.SeverityRank >= 2);
            _tabTriggers.Text = problems > 0 ? string.Format("Triggers ({0} !)", problems) : string.Format("Triggers ({0})", _triggerRows.Count);
            _lblTriggers.Text = _snapshot.TriggerRegistrationsChecked
                ? string.Format("{0} registration(s); {1} problem(s).", _snapshot.TriggerRegistrations.Count, problems)
                : _snapshot.TriggerRegistrationsNote ?? "Trigger registrations were not checked.";
            ShowTriggerDetails();
        }

        internal static List<TriggerRow> BuildTriggerRows(AuditSnapshot snapshot)
        {
            var rows = new List<TriggerRow>();
            if (snapshot == null || !snapshot.TriggerRegistrationsChecked)
            {
                return rows;
            }

            var flows = snapshot.Flows.GroupBy(f => f.WorkflowId).ToDictionary(g => g.Key, g => g.First());
            var registrations = snapshot.TriggerRegistrations ?? new List<TriggerRegistrationInfo>();
            var perFlow = registrations.Where(r => r.WorkflowId.HasValue).GroupBy(r => r.WorkflowId.Value).ToDictionary(g => g.Key, g => g.Count());

            foreach (var registration in registrations)
            {
                FlowInventoryItem flow = null;
                if (registration.WorkflowId.HasValue) flows.TryGetValue(registration.WorkflowId.Value, out flow);

                if (flow == null && registration.WorkflowId.HasValue && !string.IsNullOrEmpty(snapshot.SolutionUniqueName))
                {
                    continue; // Belongs to a flow outside the audited solution.
                }

                var row = new TriggerRow
                {
                    Registration = registration,
                    FlowItem = flow,
                    Flow = flow != null ? flow.Name : registration.WorkflowId.HasValue ? "(flow not found: " + registration.WorkflowId.Value.ToString("D") + ")" : "(not linked to a flow)",
                    FlowState = flow != null ? flow.State.ToString() : string.Empty,
                    Table = registration.EntityName,
                    Event = flow != null && flow.DataverseTrigger != null ? DataverseTriggerInfo.MessageName(flow.DataverseTrigger.Message) : registration.SdkMessageName,
                    Scope = DataverseTriggerInfo.ScopeName(registration.Scope),
                    Owner = registration.OwnerName,
                    OwnerState = registration.OwnerState,
                    Registered = registration.ModifiedOn.HasValue ? registration.ModifiedOn.Value.ToLocalTime() : (DateTime?)null
                };

                var on = flow != null && flow.State == Core.Models.FlowState.On;
                int count;
                if (registration.OwnerIsDisabled == true)
                {
                    row.Set(on ? 4 : 2, "Owner account is disabled",
                        "Dataverse can't deliver events through a registration whose owner is disabled. The flow stays On but never starts.");
                }
                else if (registration.OwnerIsUnlicensedOrAdministrative)
                {
                    row.Set(on ? 3 : 2, "Owner unlicensed or administrative",
                        "The owner is enabled but " + registration.OwnerState.ToLowerInvariant() + ". Such registrations can stop delivering events silently, with no error logged.");
                }
                else if (registration.WorkflowId.HasValue && perFlow.TryGetValue(registration.WorkflowId.Value, out count) && count > 1)
                {
                    row.Set(2, "Duplicate registration",
                        string.Format("This flow has {0} active registrations, so one change can start it {0} times.", count));
                }
                else if (flow == null && registration.WorkflowId.HasValue)
                {
                    row.Set(1, "Flow not found",
                        "The registration is named after a flow that isn't in this environment any more. It may be left over from a deleted flow.");
                }
                else if (!registration.WorkflowId.HasValue)
                {
                    row.Set(1, "Not linked",
                        "This registration uses an older name format, so the tool can't tell which flow it belongs to.");
                }
                else
                {
                    row.Set(0, "OK", "The registration exists and its owner is an active account.");
                }

                rows.Add(row);
            }

            foreach (var flow in snapshot.Flows.Where(f => f.State == Core.Models.FlowState.On && f.DataverseTrigger != null && !string.IsNullOrEmpty(f.DataverseTrigger.TableName)))
            {
                if (registrations.Any(r => r.WorkflowId == flow.WorkflowId))
                {
                    continue;
                }

                var unlinked = registrations.Count(r => !r.WorkflowId.HasValue && string.Equals(r.EntityName, flow.DataverseTrigger.TableName, StringComparison.OrdinalIgnoreCase));
                var row = new TriggerRow
                {
                    FlowItem = flow,
                    Flow = flow.Name,
                    FlowState = flow.State.ToString(),
                    Table = flow.DataverseTrigger.TableName,
                    Event = DataverseTriggerInfo.MessageName(flow.DataverseTrigger.Message),
                    Scope = DataverseTriggerInfo.ScopeName(flow.DataverseTrigger.Scope)
                };
                if (unlinked == 0)
                {
                    row.Set(4, "Not registered", "The flow is On but Dataverse has no trigger registration for it, so it can't start.");
                }
                else
                {
                    row.Set(2, "Registration not found by name",
                        string.Format("No registration is named after this flow; {0} unlinked registration(s) on this table may include it.", unlinked));
                }

                rows.Add(row);
            }

            return rows;
        }

        private TriggerRow SelectedTriggerRow()
        {
            return _gridTriggers.CurrentRow != null ? _gridTriggers.CurrentRow.DataBoundItem as TriggerRow : null;
        }

        private void ShowTriggerDetails()
        {
            var row = SelectedTriggerRow();
            _btnTriggerOpenFlow.Enabled = row != null && row.FlowItem != null;
            _btnTriggerCopyQuery.Enabled = row != null && row.Registration != null && row.Registration.OwnerId.HasValue;
            _txtTriggerDetails.Clear();

            if (_snapshot == null)
            {
                return;
            }

            if (!_snapshot.TriggerRegistrationsChecked)
            {
                AppendLine(_txtTriggerDetails, "Trigger registrations were not checked.", bold: true);
                AppendLine(_txtTriggerDetails, _snapshot.TriggerRegistrationsNote ?? string.Empty);
                AppendLine(_txtTriggerDetails, "Reading the callbackregistration table usually needs the System Administrator role. Run the audit with such an account.");
                return;
            }

            if (row == null)
            {
                AppendLine(_txtTriggerDetails, "Select a row to see what it means and how to fix it.", italic: true);
                return;
            }

            AppendLine(_txtTriggerDetails, string.Format("{0}: {1}", row.Problem, row.Flow), bold: true, size: 1.1f, color: SeverityTextColor(row.SeverityRank >= 4 ? Severity.Critical : row.SeverityRank == 3 ? Severity.High : row.SeverityRank == 2 ? Severity.Warning : Severity.Info));
            AppendLine(_txtTriggerDetails, row.Explanation);
            AppendLine(_txtTriggerDetails, string.Empty);

            if (row.SeverityRank >= 2)
            {
                AppendLine(_txtTriggerDetails, "How to fix", bold: true);
                AppendLine(_txtTriggerDetails, "1. Turn the flow off.");
                AppendLine(_txtTriggerDetails, "2. Delete its trigger registration(s) if they are still there (needed when the old owner is still enabled, or for duplicates).");
                AppendLine(_txtTriggerDetails, "3. Turn the flow on while signed in as an active, licensed account, ideally a service account that won't be disabled.");
                AppendLine(_txtTriggerDetails, "4. Check that exactly one registration exists, owned by that account, then test with a new or changed row.");
                AppendLine(_txtTriggerDetails, string.Empty);
            }

            var baseUrl = (_snapshot.EnvironmentUrl ?? string.Empty).TrimEnd('/');
            if (row.Registration != null)
            {
                AppendLine(_txtTriggerDetails, "Registration", bold: true);
                AppendLine(_txtTriggerDetails, string.Format("Id: {0}    Name: {1}", row.Registration.Id, row.Registration.Name));
                AppendLine(_txtTriggerDetails, string.Format("Owner: {0} ({1})    Last registered: {2}", row.Registration.OwnerName, row.Registration.OwnerState, row.Registered.HasValue ? row.Registered.Value.ToString("g") : "-"));
                if (!string.IsNullOrEmpty(row.Registration.FilterExpression)) AppendLine(_txtTriggerDetails, "Row filter: " + row.Registration.FilterExpression);
                if (!string.IsNullOrEmpty(row.Registration.FilteringAttributes)) AppendLine(_txtTriggerDetails, "Columns: " + row.Registration.FilteringAttributes);
                if (baseUrl.Length > 0)
                {
                    AppendLine(_txtTriggerDetails, "Web API (read-only):", color: SystemColors.GrayText);
                    AppendLine(_txtTriggerDetails, string.Format("{0}/api/data/v9.2/callbackregistrations({1})?$select=name,entityname,scope,filterexpression,softdeletestatus,modifiedon,_ownerid_value", baseUrl, row.Registration.Id), color: SystemColors.GrayText);
                    if (row.Registration.OwnerId.HasValue)
                    {
                        AppendLine(_txtTriggerDetails, OwnerQuery(row.Registration), color: SystemColors.GrayText);
                    }
                }
            }

            if (row.FlowItem != null && row.FlowItem.TriggerConditions.Count > 0)
            {
                AppendLine(_txtTriggerDetails, string.Empty);
                AppendLine(_txtTriggerDetails, "Trigger conditions (the flow only starts when all are true):", bold: true);
                foreach (var condition in row.FlowItem.TriggerConditions) AppendLine(_txtTriggerDetails, condition);
            }
        }

        private string OwnerQuery(TriggerRegistrationInfo registration)
        {
            var baseUrl = (_snapshot != null ? _snapshot.EnvironmentUrl ?? string.Empty : string.Empty).TrimEnd('/');
            return string.Format(
                "{0}/api/data/v9.2/callbackregistrations?$select=name,entityname,scope,modifiedon&$filter=_ownerid_value eq {1} and softdeletestatus eq 0",
                baseUrl, registration.OwnerId.Value.ToString("D"));
        }

        private void CopyTriggerQuery()
        {
            var row = SelectedTriggerRow();
            if (row == null || row.Registration == null || !row.Registration.OwnerId.HasValue) return;
            try
            {
                Clipboard.SetText(OwnerQuery(row.Registration));
                SetStatus("Copied the query that lists the trigger registrations of " + row.Registration.OwnerName + ".");
            }
            catch (Exception ex)
            {
                SetStatus("Could not copy: " + ex.Message);
            }
        }

        private void OpenSelectedTriggerFlow()
        {
            var row = SelectedTriggerRow();
            var environmentId = EffectiveEnvironmentId();
            if (row == null || row.FlowItem == null) return;
            if (string.IsNullOrEmpty(environmentId))
            {
                MessageBox.Show(this, "The environment id is unknown, so the flow cannot be opened. Set it in Settings.", "Open flow", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            OpenUrl(string.Format("https://make.powerautomate.com/environments/{0}/flows/{1}/details", Uri.EscapeDataString(environmentId), row.FlowItem.WorkflowId.ToString("D")));
        }

        private void ClearTriggers()
        {
            _triggerRows = new List<TriggerRow>();
            _gridTriggers.DataSource = null;
            _cboTriggerOwner.Items.Clear();
            _txtTriggerDetails.Clear();
            _lblTriggers.Text = "Run an audit to read trigger registrations.";
            _tabTriggers.Text = "Triggers";
        }
    }

    /// <summary>Row of the Triggers grid.</summary>
    public sealed class TriggerRow
    {
        [Browsable(false)] public TriggerRegistrationInfo Registration { get; set; }
        [Browsable(false)] public FlowInventoryItem FlowItem { get; set; }
        [Browsable(false)] public int SeverityRank { get; set; }
        [Browsable(false)] public string Explanation { get; set; }

        [DisplayName("Severity")] public string Severity { get; set; }
        [DisplayName("Problem")] public string Problem { get; set; }
        [DisplayName("Flow")] public string Flow { get; set; }
        [DisplayName("State")] public string FlowState { get; set; }
        [DisplayName("Table")] public string Table { get; set; }
        [DisplayName("Event")] public string Event { get; set; }
        [DisplayName("Scope")] public string Scope { get; set; }
        [DisplayName("Registration owner")] public string Owner { get; set; }
        [DisplayName("Owner status")] public string OwnerState { get; set; }
        [DisplayName("Last registered")] public DateTime? Registered { get; set; }

        internal void Set(int rank, string problem, string explanation)
        {
            SeverityRank = rank;
            Severity = rank >= 4 ? "Critical" : rank == 3 ? "High" : rank == 2 ? "Warning" : rank == 1 ? "Info" : "OK";
            Problem = problem;
            Explanation = explanation;
        }
    }
}
