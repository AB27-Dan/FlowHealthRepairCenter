using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using FlowHealthRepairCenter.Core.Audit;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Parsing;
using FlowHealthRepairCenter.Management;
using Microsoft.Xrm.Sdk;

namespace FlowHealthRepairCenter.Dataverse
{
    public sealed class AuditRequest
    {
        public string EnvironmentName { get; set; }
        public string EnvironmentUrl { get; set; }
        public Guid OrganizationId { get; set; }
        public string EnvironmentId { get; set; }

        /// <summary>Null means every cloud flow in the environment.</summary>
        public SolutionSummary Solution { get; set; }

        /// <summary>Optional. When set, connection statuses are read from the management API.</summary>
        public IConnectionHealthSource HealthSource { get; set; }

        /// <summary>Use the admin connections endpoint (needs a Power Platform admin role).</summary>
        public bool AdminScope { get; set; }

        /// <summary>Output: connections returned by the health check (used to offer repair targets).</summary>
        public IReadOnlyList<ConnectionStatusInfo> RetrievedConnections { get; set; }
    }

    /// <summary>
    /// Runs a read-only audit: inventory -> references -> definitions -> parse -> connection health -> rules.
    /// This class performs no writes of any kind.
    /// </summary>
    public sealed class FlowAuditService
    {
        private readonly WorkflowRepository _workflows;
        private readonly ConnectionReferenceRepository _references;
        private readonly AuditEngine _engine;
        private readonly TriggerRegistrationRepository _triggers;

        public FlowAuditService(IOrganizationService service)
            : this(new WorkflowRepository(service), new ConnectionReferenceRepository(service), AuditEngine.CreateDefault(), new TriggerRegistrationRepository(service))
        {
        }

        public FlowAuditService(WorkflowRepository workflows, ConnectionReferenceRepository references, AuditEngine engine, TriggerRegistrationRepository triggers = null)
        {
            _triggers = triggers;
            if (workflows == null) throw new ArgumentNullException("workflows");
            if (references == null) throw new ArgumentNullException("references");
            if (engine == null) throw new ArgumentNullException("engine");

            _workflows = workflows;
            _references = references;
            _engine = engine;
        }

        public static string ToolVersion
        {
            get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(); }
        }

        /// <param name="progress">Receives (percent 0-100, message). Called from the worker thread.</param>
        public AuditSnapshot Run(AuditRequest request, CancellationToken cancellationToken, Action<int, string> progress)
        {
            if (request == null)
            {
                throw new ArgumentNullException("request");
            }

            Action<int, string> report = progress ?? ((p, m) => { });
            var solutionId = request.Solution != null ? request.Solution.Id : (Guid?)null;

            report(5, "Loading cloud flows...");
            var flows = _workflows.GetCloudFlows(
                solutionId,
                cancellationToken,
                count => report(5, string.Format("Loading cloud flows... {0}", count)));

            report(15, string.Format("Loading solution membership for {0} flows...", flows.Count));
            _workflows.LoadSolutionMembership(flows, cancellationToken);

            report(22, "Loading connection references...");
            var references = _references.GetAll(cancellationToken);

            report(28, "Loading flow definitions...");
            var ids = flows.Select(f => f.WorkflowId).ToList();
            var definitions = _workflows.GetDefinitions(
                ids,
                cancellationToken,
                50,
                loaded => report(
                    28 + (ids.Count == 0 ? 55 : (int)(55.0 * loaded / ids.Count)),
                    string.Format("Loading flow definitions... {0}/{1}", loaded, ids.Count)));

            report(84, "Analysing definitions...");
            foreach (var flow in flows)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string clientData;
                if (!definitions.TryGetValue(flow.WorkflowId, out clientData))
                {
                    flow.DefinitionLoaded = false;
                    flow.DefinitionError = "The flow definition could not be retrieved (check read privileges on Process).";
                    continue;
                }

                flow.DefinitionLoaded = true;
                var parsed = FlowDefinitionParser.Parse(flow.WorkflowId, clientData);
                if (!parsed.Success)
                {
                    flow.DefinitionError = parsed.Error;
                }

                flow.References.Clear();
                flow.References.AddRange(parsed.References);
                flow.ChildFlowIds.Clear();
                flow.ChildFlowIds.AddRange(parsed.ChildFlowIds);
                flow.DataverseTrigger = parsed.DataverseTrigger;
                flow.TriggerConditions.Clear();
                flow.TriggerConditions.AddRange(parsed.TriggerConditions);
            }

            var registrations = new List<TriggerRegistrationInfo>();
            var triggersChecked = false;
            string triggersNote;
            if (_triggers == null)
            {
                triggersNote = "Not checked.";
            }
            else
            {
                report(86, "Reading Dataverse trigger registrations...");
                try
                {
                    registrations = _triggers.GetActive(cancellationToken);
                    LinkRegistrations(registrations, flows);
                    triggersChecked = true;
                    triggersNote = string.Format("Checked {0} trigger registrations.", registrations.Count);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Reading callbackregistration usually needs the System Administrator role.
                    triggersNote = "Not checked (trigger registrations could not be read; System Administrator is usually needed): " + ex.Message;
                }
            }

            var healthChecked = false;
            string healthNote;
            if (request.HealthSource == null)
            {
                healthNote = "Not checked: not signed in to Power Platform.";
            }
            else if (string.IsNullOrWhiteSpace(request.EnvironmentId))
            {
                healthNote = "Not checked: the environment id is unknown (set it in Settings).";
            }
            else
            {
                report(88, "Checking connection health...");
                try
                {
                    var connections = request.HealthSource.GetConnections(request.EnvironmentId, request.AdminScope, cancellationToken);
                    ConnectionHealthClient.ApplyHealth(references, connections, request.AdminScope);
                    request.RetrievedConnections = connections;
                    healthChecked = true;
                    healthNote = string.Format(
                        "Checked {0} connections with {1} scope.",
                        connections.Count,
                        request.AdminScope ? "admin" : "user");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // The audit is still valid without health data; everything stays "NotChecked".
                    healthNote = "Not checked: " + ex.Message;
                }
            }

            report(95, "Running audit rules...");
            var context = new AuditContext(flows, references, request.Solution == null, healthChecked)
            {
                TriggerRegistrations = registrations,
                TriggerRegistrationsChecked = triggersChecked
            };
            var findings = _engine.Run(context);

            report(100, "Audit complete.");

            return new AuditSnapshot(
                request.EnvironmentName,
                request.EnvironmentUrl,
                request.Solution == null ? "All cloud flows" : "Solution: " + request.Solution.UniqueName,
                ToolVersion,
                flows,
                references,
                findings)
            {
                OrganizationId = request.OrganizationId,
                EnvironmentId = request.EnvironmentId,
                SolutionUniqueName = request.Solution != null ? request.Solution.UniqueName : null,
                ConnectionHealthChecked = healthChecked,
                ConnectionHealthNote = healthNote,
                TriggerRegistrationsChecked = triggersChecked,
                TriggerRegistrationsNote = triggersNote,
                TriggerRegistrations = registrations
            };
        }

        /// <summary>Sets the flow name on registrations whose name links them to an audited flow.</summary>
        internal static void LinkRegistrations(IList<TriggerRegistrationInfo> registrations, IList<FlowInventoryItem> flows)
        {
            var names = flows.GroupBy(f => f.WorkflowId).ToDictionary(g => g.Key, g => g.First().Name);
            foreach (var registration in registrations)
            {
                string name;
                if (registration.WorkflowId.HasValue && names.TryGetValue(registration.WorkflowId.Value, out name))
                {
                    registration.FlowName = name;
                }
            }
        }
    }
}
