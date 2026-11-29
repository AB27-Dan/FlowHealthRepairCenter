using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using FlowHealthRepairCenter.Core.Compare;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Reporting;

namespace FlowHealthRepairCenter.UI
{
    /// <summary>Compare the current audit with a snapshot exported from another environment (FHRC007).</summary>
    public partial class FlowHealthControl
    {
        private AuditSnapshot _baseline;
        private IReadOnlyList<SnapshotDifference> _differences = new List<SnapshotDifference>();

        private void LoadBaseline()
        {
            using (var dialog = new OpenFileDialog { Filter = "Audit snapshot (*.json)|*.json", Title = "Load baseline snapshot" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    _baseline = ReportExporter.ReadSnapshotJson(dialog.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "The file could not be read as an audit snapshot: " + ex.Message, "Load baseline", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }

            RefreshComparison();
            _tabs.SelectedTab = _tabCompare;
        }

        private void RefreshComparison()
        {
            if (_baseline == null)
            {
                UpdateCompareCommandState();
                return;
            }

            _lblBaseline.Text = string.Format(
                "Baseline: {0} ({1}, {2:yyyy-MM-dd HH:mm} UTC){3}",
                _baseline.EnvironmentName,
                _baseline.ScopeDescription,
                _baseline.CapturedOnUtc,
                _snapshot == null ? " - run an audit here to compare." : string.Empty);

            _differences = _snapshot == null ? new List<SnapshotDifference>() : SnapshotComparer.Compare(_baseline, _snapshot);

            if (_snapshot != null && !string.Equals(_baseline.SolutionUniqueName ?? string.Empty, _snapshot.SolutionUniqueName ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                _lblBaseline.Text += "  Warning: the two audits have different scopes.";
            }

            var rows = _differences.Select(d => new DifferenceRow
            {
                Difference = d,
                Severity = d.Severity.ToString(),
                SeverityRank = (int)d.Severity,
                Category = d.Category,
                Name = d.Key,
                Kind = d.Kind == DifferenceKind.OnlyInBaseline ? "Only in baseline"
                     : d.Kind == DifferenceKind.OnlyInCurrent ? "Only here"
                     : "Changed",
                Property = d.Property,
                Baseline = d.BaselineValue,
                Current = d.CurrentValue,
                Note = d.Note
            }).ToList();

            _gridDifferences.DataSource = new SortableBindingList<DifferenceRow>(rows);
            Weights(_gridDifferences, new Dictionary<string, float>
            {
                { "Severity", 8 }, { "Category", 12 }, { "Name", 22 }, { "Kind", 10 }, { "Property", 12 },
                { "Baseline", 14 }, { "Current", 14 }, { "Note", 24 }
            });

            _tabCompare.Text = _snapshot == null ? "Compare" : string.Format("Compare ({0})", rows.Count);
            UpdateCompareCommandState();
        }

        private void ExportDifferences()
        {
            if (_baseline == null || _snapshot == null)
            {
                return;
            }

            ExportWith("CSV file (*.csv)|*.csv",
                string.Format("FHRC_compare_{0}_vs_{1}.csv", SafeFileName(_baseline.EnvironmentName), SafeFileName(_snapshot.EnvironmentName)),
                p => ReportExporter.WriteDifferencesCsv(_differences, _baseline, _snapshot, p));
        }

        private void ClearComparison()
        {
            // The baseline file stays loaded (it usually comes from another environment); only the result is reset.
            _differences = new List<SnapshotDifference>();
            _gridDifferences.DataSource = null;
            _tabCompare.Text = "Compare";
            if (_baseline != null)
            {
                _lblBaseline.Text = string.Format("Baseline: {0} - run an audit here to compare.", _baseline.EnvironmentName);
            }
            UpdateCompareCommandState();
        }

        private void UpdateCompareCommandState()
        {
            _btnLoadBaseline.Enabled = !_busy;
            _btnExportDiff.Enabled = !_busy && _baseline != null && _snapshot != null;
        }
    }
}
