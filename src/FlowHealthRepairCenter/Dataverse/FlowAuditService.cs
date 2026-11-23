using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using FlowHealthRepairCenter.Core.Audit;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Parsing;
using Microsoft.Xrm.Sdk;

namespace FlowHealthRepairCenter.Dataverse
{
    public sealed class AuditRequest
    {
        public string EnvironmentName { get; set; }
        public string EnvironmentUrl { get; set; }

        /// <summary>Null means every cloud flow in the environment.</summary>
        public SolutionSummary Solution { get; set; }
    }

    /// <summary>
    /// Runs a read-only audit: inventory -> references -> definitions -> parse -> rules.
    /// This class performs no writes of any kind.
    /// </summary>
    public sealed class FlowAuditService
    {
        private readonly WorkflowRepository _workflows;
        private readonly ConnectionReferenceRepository _references;
        private readonly AuditEngine _engine;

        public FlowAuditService(IOrganizationService service)
            : this(new WorkflowRepository(service), new ConnectionReferenceRepository(service), AuditEngine.CreateDefault())
        {
        }

        public FlowAuditService(WorkflowRepository workflows, ConnectionReferenceRepository references, AuditEngine engine)
        {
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

            report(25, "Loading connection references...");
            var references = _references.GetAll(cancellationToken);

            report(30, "Loading flow definitions...");
            var ids = flows.Select(f => f.WorkflowId).ToList();
            var definitions = _workflows.GetDefinitions(
                ids,
                cancellationToken,
                50,
                loaded => report(
                    30 + (ids.Count == 0 ? 60 : (int)(60.0 * loaded / ids.Count)),
                    string.Format("Loading flow definitions... {0}/{1}", loaded, ids.Count)));

            report(90, "Analysing definitions...");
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
            }

            report(95, "Running audit rules...");
            var context = new AuditContext(flows, references, isFullEnvironmentScope: request.Solution == null);
            var findings = _engine.Run(context);

            report(100, "Audit complete.");

            return new AuditSnapshot(
                request.EnvironmentName,
                request.EnvironmentUrl,
                request.Solution == null ? "All cloud flows" : "Solution: " + request.Solution.UniqueName,
                ToolVersion,
                flows,
                references,
                findings);
        }
    }
}
