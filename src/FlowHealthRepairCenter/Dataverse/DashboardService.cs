using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlowHealthRepairCenter.Core.Dashboard;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Management;
using Microsoft.Xrm.Sdk;

namespace FlowHealthRepairCenter.Dataverse
{
    public sealed class DashboardRequest
    {
        public DashboardRequest()
        {
            PeriodDays = 7;
            MaxRuns = 50000;
            ApiFallbackMaxFlows = 100;
        }

        /// <summary>Null means every cloud flow in the environment.</summary>
        public SolutionSummary Solution { get; set; }

        public int PeriodDays { get; set; }

        /// <summary>Upper bound on FlowRun rows read, to keep the dashboard fast on busy environments.</summary>
        public int MaxRuns { get; set; }

        /// <summary>Optional: used when the FlowRun table has no data and the user is signed in.</summary>
        public FlowRunClient ApiFallback { get; set; }
        public string EnvironmentId { get; set; }
        public int ApiFallbackMaxFlows { get; set; }

        /// <summary>Flows with a Dataverse trigger, from the last audit of the same scope (silent-flow check).</summary>
        public IList<SilentFlowCandidate> SilentCandidates { get; set; }
    }

    /// <summary>
    /// Builds the dashboard: flow states from the workflow table, run statistics from the FlowRun
    /// table, or, when that has nothing, a sample of recent runs from the Power Automate API.
    /// Read-only.
    /// </summary>
    public sealed class DashboardService
    {
        private const int ApiRunsPerFlow = 50;
        private readonly IOrganizationService _service;

        public DashboardService(IOrganizationService service)
        {
            if (service == null) throw new ArgumentNullException("service");
            _service = service;
        }

        /// <summary>
        /// Reads workflow.suspensionreasondetails for suspended flows only. Older organizations may not
        /// have the column; then no reasons are shown (the state itself is still reported).
        /// </summary>
        private Dictionary<Guid, string> ReadSuspensionReasons(IList<FlowInventoryItem> flows, CancellationToken cancellationToken)
        {
            var result = new Dictionary<Guid, string>();
            var suspended = flows.Where(f => f.State == FlowState.Suspended).Select(f => f.WorkflowId).Distinct().ToList();
            if (suspended.Count == 0)
            {
                return result;
            }

            try
            {
                for (var i = 0; i < suspended.Count; i += 200)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var query = new Microsoft.Xrm.Sdk.Query.QueryExpression("workflow")
                    {
                        ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet("workflowid", "suspensionreasondetails")
                    };
                    query.Criteria.AddCondition("workflowid", Microsoft.Xrm.Sdk.Query.ConditionOperator.In, suspended.Skip(i).Take(200).Cast<object>().ToArray());
                    foreach (var row in _service.RetrieveMultiple(query).Entities)
                    {
                        var reason = row.GetAttributeValue<string>("suspensionreasondetails");
                        if (!string.IsNullOrWhiteSpace(reason))
                        {
                            result[row.Id] = reason.Trim();
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // Column not available in this organization.
            }

            return result;
        }

        /// <summary>Counts table activity for On flows without runs. Never fails the dashboard.</summary>
        private void CheckSilentFlows(DashboardData data, DashboardRequest request, Action<int, string> report)
        {
            try
            {
                report(85, "Checking for flows that are On but not triggering...");
                var counter = new TableActivityCounter(_service);
                SilentFlowDetector.Detect(data, request.SilentCandidates, counter.Count);
            }
            catch (Exception ex)
            {
                data.SilentFlows.Clear();
                data.SilentCheckNote = "Silent-flow check failed: " + ex.Message;
            }
        }

        public DashboardData Load(DashboardRequest request, CancellationToken cancellationToken, Action<int, string> progress)
        {
            var report = progress ?? ((p, m) => { });
            var data = new DashboardData
            {
                ScopeDescription = request.Solution == null ? "All cloud flows" : "Solution: " + (request.Solution.FriendlyName ?? request.Solution.UniqueName)
            };

            report(10, "Loading flows...");
            var flows = new WorkflowRepository(_service).GetCloudFlows(request.Solution != null ? request.Solution.Id : (Guid?)null, cancellationToken);
            data.FlowsTotal = flows.Count;
            data.FlowsOn = flows.Count(f => f.State == FlowState.On);
            data.FlowsOff = flows.Count(f => f.State == FlowState.Off);
            data.FlowsSuspended = flows.Count(f => f.State == FlowState.Suspended);
            var names = flows.GroupBy(f => f.WorkflowId).ToDictionary(g => g.Key, g => g.First().Name);
            var suspensionReasons = ReadSuspensionReasons(flows, cancellationToken);
            data.Flows.AddRange(flows.GroupBy(f => f.WorkflowId).Select(g => g.First()).Select(f =>
            {
                string reason;
                suspensionReasons.TryGetValue(f.WorkflowId, out reason);
                return new DashboardFlow
                {
                    WorkflowId = f.WorkflowId,
                    Name = f.Name,
                    State = f.State,
                    StatusCode = f.StatusCode,
                    SuspensionReason = reason,
                    OwnerName = f.OwnerName,
                    OwnerIsDisabled = f.OwnerIsDisabled,
                    ModifiedOn = f.ModifiedOn
                };
            }));

            var toUtc = DateTime.UtcNow;
            var fromUtc = toUtc.AddDays(-Math.Max(1, request.PeriodDays));

            report(30, "Reading run history from Dataverse...");
            string dataverseNote;
            var repository = new FlowRunRepository(_service);
            try
            {
                var result = repository.GetRuns(fromUtc, Math.Max(1000, request.MaxRuns), cancellationToken,
                    count => report(30 + Math.Min(50, count / 1000), string.Format("Reading run history... {0} runs", count)));

                var inScope = result.Runs.Count(r => r.WorkflowId.HasValue && names.ContainsKey(r.WorkflowId.Value));
                if (inScope > 0)
                {
                    RunStatisticsBuilder.Fill(data, result.Runs, names, fromUtc, toUtc, restrictToKnownFlows: true);
                    data.RunSource = "Dataverse FlowRun table";
                    data.Truncated = result.Truncated;
                    data.RunSourceNote = result.Truncated
                        ? string.Format("Only the first {0:N0} runs were read; counts are a lower bound. Shorten the period for exact numbers.", request.MaxRuns)
                        : "Run history of solution flows stored in Dataverse.";
                    CheckSilentFlows(data, request, report);
                    report(100, "Dashboard ready.");
                    return data;
                }

                var retention = repository.GetRetentionSeconds();
                dataverseNote = retention == 0
                    ? "Run history in Dataverse (FlowRun) is turned off for this environment."
                    : "No runs in the Dataverse FlowRun table for this scope and period (only solution flows are recorded, and owners need read access to FlowRun).";
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                dataverseNote = "The Dataverse FlowRun table could not be read: " + ex.Message;
            }

            if (request.ApiFallback != null && !string.IsNullOrWhiteSpace(request.EnvironmentId))
            {
                var sample = flows
                    .Where(f => f.State == FlowState.On || f.State == FlowState.Suspended)
                    .OrderByDescending(f => f.ModifiedOn ?? DateTime.MinValue)
                    .Take(Math.Max(1, request.ApiFallbackMaxFlows))
                    .ToList();

                var runs = new List<RunRecord>();
                var errors = 0;
                for (var i = 0; i < sample.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    report(40 + (int)(55.0 * i / Math.Max(1, sample.Count)), string.Format("Reading runs from Power Automate... {0}/{1}", i + 1, sample.Count));
                    try
                    {
                        foreach (var run in request.ApiFallback.GetRecentRuns(request.EnvironmentId, sample[i].WorkflowId, ApiRunsPerFlow, cancellationToken))
                        {
                            runs.Add(new RunRecord
                            {
                                WorkflowId = sample[i].WorkflowId,
                                RunName = run.RunId,
                                StartUtc = run.StartTime,
                                EndUtc = run.EndTime,
                                Status = run.Status,
                                ErrorCode = run.ErrorCode,
                                ErrorMessage = run.ErrorMessage
                            });
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        errors++;
                    }
                }

                RunStatisticsBuilder.Fill(data, runs, names, fromUtc, toUtc, restrictToKnownFlows: true);
                data.SilentCheckNote = "Silent-flow check skipped: it needs run history from the Dataverse FlowRun table.";
                data.RunSource = "Power Automate API (sample)";
                data.Truncated = true;
                data.RunSourceNote = string.Format(
                    "{0} Showing up to the latest {1} runs of {2} active flow(s){3}{4}.",
                    dataverseNote,
                    ApiRunsPerFlow,
                    sample.Count,
                    flows.Count(f => f.State == FlowState.On || f.State == FlowState.Suspended) > sample.Count ? " (most recently modified first)" : string.Empty,
                    errors > 0 ? string.Format("; {0} flow(s) could not be read", errors) : string.Empty);
                report(100, "Dashboard ready.");
                return data;
            }

            data.RunsAvailable = false;
            data.FromUtc = fromUtc;
            data.ToUtc = toUtc;
            data.RunSource = "Not available";
            data.RunSourceNote = dataverseNote + " Sign in to Power Platform to read runs from the Power Automate API instead.";
            report(100, "Dashboard ready.");
            return data;
        }
    }
}
