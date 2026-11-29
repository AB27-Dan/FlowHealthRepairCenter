using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;
using FlowHealthRepairCenter.Management;
using Label = System.Windows.Forms.Label;

namespace FlowHealthRepairCenter.UI
{
    internal static class DialogLayout
    {
        public static Form Prepare(Form form, string title, Size size)
        {
            form.Text = title;
            form.Font = SystemFonts.MessageBoxFont;
            form.AutoScaleMode = AutoScaleMode.Font;
            form.StartPosition = FormStartPosition.CenterParent;
            form.ClientSize = size;
            form.MinimizeBox = false;
            form.MaximizeBox = false;
            form.ShowInTaskbar = false;
            form.FormBorderStyle = FormBorderStyle.Sizable;
            form.Padding = new Padding(10);
            return form;
        }

        public static FlowLayoutPanel Buttons(params Button[] buttons)
        {
            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Padding = new Padding(0, 8, 0, 0)
            };
            foreach (var button in buttons)
            {
                button.AutoSize = true;
                button.MinimumSize = new Size(90, 28);
                panel.Controls.Add(button);
            }
            return panel;
        }

        public static Label Text(string text, bool bold = false)
        {
            var label = new Label
            {
                Text = text,
                Dock = DockStyle.Top,
                AutoSize = true,
                MaximumSize = new Size(760, 0),
                Padding = new Padding(0, 0, 0, 6)
            };
            if (bold)
            {
                label.Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold);
            }
            return label;
        }
    }

    /// <summary>Shows the device code. Non-modal: sign-in completes in the background worker.</summary>
    internal sealed class DeviceCodeDialog : Form
    {
        public DeviceCodeDialog(DeviceCodeInfo info)
        {
            DialogLayout.Prepare(this, "Sign in to Power Platform", new Size(520, 230));
            FormBorderStyle = FormBorderStyle.FixedDialog;

            var code = new TextBox
            {
                Text = info.UserCode,
                ReadOnly = true,
                Dock = DockStyle.Top,
                Font = new Font(FontFamily.GenericMonospace, 18f, FontStyle.Bold),
                TextAlign = HorizontalAlignment.Center
            };

            var open = new Button { Text = "Copy code and open sign-in page" };
            open.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(info.UserCode);
                    Process.Start(new ProcessStartInfo(info.VerificationUri) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message + Environment.NewLine + info.VerificationUri, "Sign in", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            var hide = new Button { Text = "Hide" };
            hide.Click += (s, e) => Hide();

            // WinForms docks the last-added control first (outermost), so add from the inside out.
            Controls.Add(DialogLayout.Text("Use the XrmToolBox Cancel button to stop waiting. Tokens are kept in memory only.", false));
            Controls.Add(code);
            Controls.Add(DialogLayout.Text("Open " + info.VerificationUri + " and enter this code:", true));
            Controls.Add(DialogLayout.Buttons(hide, open));
        }
    }

    /// <summary>Lets the user choose the new connection for a reference and shows the impact.</summary>
    internal sealed class RebindDialog : Form
    {
        private readonly ListBox _candidates;

        public RebindDialog(ConnectionReferenceInfo reference, IReadOnlyList<ConnectionCandidate> candidates, IList<string> impactedFlows, bool fullScope)
        {
            DialogLayout.Prepare(this, "Plan: rebind connection reference", new Size(780, 520));

            _candidates = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
            _candidates.Items.AddRange(candidates.Cast<object>().ToArray());

            var flows = new ListBox { Dock = DockStyle.Bottom, Height = 110, IntegralHeight = false };
            flows.Items.AddRange(impactedFlows.Cast<object>().ToArray());

            var ok = new Button { Text = "Add to plan", DialogResult = DialogResult.OK, Enabled = false };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            _candidates.SelectedIndexChanged += (s, e) => ok.Enabled = _candidates.SelectedItem != null;
            _candidates.DoubleClick += (s, e) =>
            {
                if (_candidates.SelectedItem != null)
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };
            AcceptButton = ok;
            CancelButton = cancel;

            var impactText = string.Format(
                "This changes the connection for every flow that uses the reference ({0} audited flow{1}){2}. Canvas apps are not analysed.",
                impactedFlows.Count,
                impactedFlows.Count == 1 ? string.Empty : "s",
                fullScope ? string.Empty : "; only the audited solution was analysed");

            var impactLabel = DialogLayout.Text(impactText);
            impactLabel.Dock = DockStyle.Bottom;
            impactLabel.Padding = new Padding(0, 6, 0, 4);

            // WinForms docks the last-added control first (outermost), so add from the inside out.
            Controls.Add(_candidates);
            Controls.Add(DialogLayout.Text("New connection (same connector; connections confirmed as Connected are listed first):", true));
            Controls.Add(DialogLayout.Text(string.Format(
                "Reference: {0}{1}Connector: {2}{1}Current connection: {3} ({4})",
                reference.LogicalName,
                Environment.NewLine,
                reference.ConnectorName,
                reference.IsBound ? reference.ConnectionId : "(none)",
                reference.HealthState), true));
            Controls.Add(impactLabel);
            Controls.Add(flows);
            Controls.Add(DialogLayout.Buttons(cancel, ok));
        }

        public ConnectionCandidate SelectedCandidate
        {
            get { return _candidates.SelectedItem as ConnectionCandidate; }
        }
    }

    /// <summary>
    /// Explicit approval: nothing is pre-selected, every item must be ticked, and the user must
    /// confirm the target environment before the execute button is enabled.
    /// </summary>
    internal sealed class ApprovalDialog : Form
    {
        private readonly CheckedListBox _items;
        private readonly List<RepairItem> _ready;

        public ApprovalDialog(string environmentName, string environmentUrl, IList<RepairItem> ready, bool allowUnverified, IList<RepairItem> notReady = null)
        {
            _ready = ready.ToList();
            DialogLayout.Prepare(this, "Approve changes", new Size(820, 560));

            _items = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, HorizontalScrollbar = true };
            foreach (var item in _ready)
            {
                _items.Items.Add(string.Format(
                    "{0}{1}",
                    item.Describe(),
                    item.ImpactedFlows.Count > 1 ? string.Format("  [affects {0} flows]", item.ImpactedFlows.Count) : string.Empty), false);
            }

            var details = new TextBox
            {
                Dock = DockStyle.Bottom,
                Height = 140,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical
            };

            var acknowledge = new CheckBox
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                Text = "I have reviewed the checks and want to apply the ticked changes to " + environmentName,
                Padding = new Padding(0, 6, 0, 0)
            };

            var execute = new Button { Text = "Execute", DialogResult = DialogResult.OK, Enabled = false };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            var tickAll = new Button { Text = "Tick all" };
            var untickAll = new Button { Text = "Untick all" };
            tickAll.Click += (s, e) =>
            {
                for (var i = 0; i < _items.Items.Count; i++) _items.SetItemChecked(i, true);
            };
            untickAll.Click += (s, e) =>
            {
                for (var i = 0; i < _items.Items.Count; i++) _items.SetItemChecked(i, false);
            };
            CancelButton = cancel;

            Action refresh = () =>
            {
                var count = _items.CheckedIndices.Count;
                execute.Enabled = count > 0 && acknowledge.Checked;
                execute.Text = count == 1 ? "Execute 1 change" : "Execute " + count + " changes";
            };

            _items.ItemCheck += (s, e) => BeginInvoke(refresh);
            acknowledge.CheckedChanged += (s, e) => refresh();
            _items.SelectedIndexChanged += (s, e) =>
            {
                if (_items.SelectedIndex < 0) return;
                var item = _ready[_items.SelectedIndex];
                details.Text = string.Join(Environment.NewLine, item.Checks.Select(c => string.Format("[{0}] {1}: {2}", c.Outcome, c.Name, c.Detail)))
                               + (item.ImpactedFlows.Count > 0 ? Environment.NewLine + "Flows: " + string.Join(", ", item.ImpactedFlows) : string.Empty);
            };

            // WinForms docks the last-added control first (outermost), so add from the inside out.
            Controls.Add(_items);
            Controls.Add(DialogLayout.Text("Tick each change to apply. Changes run one at a time, are verified, and are recorded in an execution report.", false));
            if (allowUnverified)
            {
                var warning = DialogLayout.Text("Unverified target connections are allowed for this plan.", true);
                warning.ForeColor = Color.FromArgb(160, 20, 30);
                Controls.Add(warning);
            }
            Controls.Add(DialogLayout.Text(string.Format("Target environment: {0}  {1}", environmentName, environmentUrl), true));
            if (notReady != null && notReady.Count > 0)
            {
                var skipped = DialogLayout.Text(string.Format(
                    "{0} item(s) are not Ready and will not run: {1}",
                    notReady.Count,
                    string.Join("; ", notReady.Take(8).Select(i => i.TargetName + " (" + i.Status + ")")) + (notReady.Count > 8 ? "; ..." : string.Empty)));
                skipped.Dock = DockStyle.Bottom;
                Controls.Add(skipped);
            }
            Controls.Add(details);
            Controls.Add(acknowledge);
            Controls.Add(DialogLayout.Buttons(cancel, execute, untickAll, tickAll));

            refresh();
        }

        public ICollection<Guid> ApprovedItemIds
        {
            get
            {
                return new HashSet<Guid>(_items.CheckedIndices.Cast<int>().Select(i => _ready[i].ItemId));
            }
        }
    }

    internal sealed class SettingsDialog : Form
    {
        public SettingsDialog(PluginSettings settings)
        {
            DialogLayout.Prepare(this, "Flow Health & Repair Center settings", new Size(620, 460));

            var grid = new PropertyGrid
            {
                Dock = DockStyle.Fill,
                SelectedObject = settings,
                ToolbarVisible = false,
                PropertySort = PropertySort.Categorized
            };

            var ok = new Button { Text = "Save", DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            AcceptButton = ok;
            CancelButton = cancel;

            Controls.Add(grid);
            Controls.Add(DialogLayout.Buttons(cancel, ok));
        }
    }
}
