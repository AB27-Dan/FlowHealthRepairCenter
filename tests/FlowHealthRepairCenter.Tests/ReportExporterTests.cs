using System;
using System.IO;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Reporting;
using Xunit;

namespace FlowHealthRepairCenter.Tests
{
    public class ReportExporterTests
    {
        [Theory]
        [InlineData(null, "")]
        [InlineData("plain", "plain")]
        [InlineData("a,b", "\"a,b\"")]
        [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
        [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
        [InlineData("=SUM(A1)", "'=SUM(A1)")]
        [InlineData("+1", "'+1")]
        [InlineData("@cmd", "'@cmd")]
        public void Csv_values_are_escaped_and_formula_safe(string input, string expected)
        {
            Assert.Equal(expected, ReportExporter.Escape(input));
        }

        [Fact]
        public void Findings_csv_contains_header_and_context()
        {
            var finding = new AuditFinding
            {
                RuleId = "FHRC001",
                Severity = Severity.Critical,
                Status = FindingStatus.Confirmed,
                WorkflowId = Guid.NewGuid(),
                FlowName = "Approval",
                ConnectionReferenceLogicalName = "contoso_missing",
                Title = "Missing connection reference"
            };
            var snapshot = new AuditSnapshot("Contoso Test", "https://contoso-test.crm.dynamics.com", "All cloud flows", "0.1.0.0",
                new FlowInventoryItem[0], new ConnectionReferenceInfo[0], new[] { finding });

            var path = Path.GetTempFileName();
            try
            {
                ReportExporter.WriteFindingsCsv(snapshot, path);
                var text = File.ReadAllText(path);

                Assert.Contains("Severity,Status,RuleId", text);
                Assert.Contains("Contoso Test", text);
                Assert.Contains("contoso_missing", text);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Snapshot_json_never_contains_definitions()
        {
            var flow = new FlowInventoryItem { WorkflowId = Guid.NewGuid(), Name = "Flow", DefinitionLoaded = true };
            var snapshot = new AuditSnapshot("Env", "https://env", "All cloud flows", "0.1.0.0",
                new[] { flow }, new ConnectionReferenceInfo[0], new AuditFinding[0]);

            var path = Path.GetTempFileName();
            try
            {
                ReportExporter.WriteSnapshotJson(snapshot, path);
                var text = File.ReadAllText(path);

                Assert.DoesNotContain("clientdata", text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("\"Name\": \"Flow\"", text);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
