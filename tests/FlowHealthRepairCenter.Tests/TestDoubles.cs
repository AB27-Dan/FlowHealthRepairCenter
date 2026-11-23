using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Repair;
using FlowHealthRepairCenter.Management;

namespace FlowHealthRepairCenter.Tests
{
    /// <summary>In-memory Dataverse for the repair engine. Counts every write.</summary>
    internal sealed class FakeGateway : IRepairGateway
    {
        public FakeGateway()
        {
            OrganizationId = Guid.NewGuid();
            References = new Dictionary<Guid, LiveConnectionReference>();
            Flows = new Dictionary<Guid, LiveFlow>();
            NoWriteAccess = new HashSet<Guid>();
        }

        public Guid OrganizationId { get; set; }
        public Dictionary<Guid, LiveConnectionReference> References { get; private set; }
        public Dictionary<Guid, LiveFlow> Flows { get; private set; }
        public HashSet<Guid> NoWriteAccess { get; private set; }
        public int Writes { get; private set; }
        public int Reads { get; private set; }

        /// <summary>Thrown by writes (after applying the change when <see cref="ApplyBeforeThrowing"/>).</summary>
        public Exception WriteError { get; set; }
        public bool ApplyBeforeThrowing { get; set; }

        /// <summary>Simulates an asynchronous change that is never observed.</summary>
        public bool WritesNeverVisible { get; set; }

        /// <summary>Runs before the first read of a target, e.g. to simulate a concurrent change.</summary>
        public Action<Guid> OnRead { get; set; }

        public Guid GetOrganizationId()
        {
            return OrganizationId;
        }

        public LiveConnectionReference GetConnectionReference(Guid id)
        {
            Reads++;
            if (OnRead != null) OnRead(id);
            LiveConnectionReference value;
            return References.TryGetValue(id, out value) ? Copy(value) : null;
        }

        public LiveFlow GetFlow(Guid id)
        {
            Reads++;
            if (OnRead != null) OnRead(id);
            LiveFlow value;
            return Flows.TryGetValue(id, out value) ? new LiveFlow { Id = value.Id, Name = value.Name, State = value.State } : null;
        }

        public bool CanWrite(string entityLogicalName, Guid id)
        {
            return !NoWriteAccess.Contains(id);
        }

        public void SetConnectionReferenceConnection(Guid id, string connectionId)
        {
            Writes++;
            if (WriteError != null && !ApplyBeforeThrowing) throw WriteError;
            if (!WritesNeverVisible) References[id].ConnectionId = connectionId;
            if (WriteError != null) throw WriteError;
        }

        public void SetFlowState(Guid id, FlowState state)
        {
            Writes++;
            if (WriteError != null && !ApplyBeforeThrowing) throw WriteError;
            if (!WritesNeverVisible) Flows[id].State = state;
            if (WriteError != null) throw WriteError;
        }

        private static LiveConnectionReference Copy(LiveConnectionReference value)
        {
            return new LiveConnectionReference
            {
                Id = value.Id,
                LogicalName = value.LogicalName,
                ConnectorId = value.ConnectorId,
                ConnectionId = value.ConnectionId,
                IsActive = value.IsActive
            };
        }
    }

    /// <summary>HttpMessageHandler that replays queued responses and records requests.</summary>
    internal sealed class FakeHttpHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>();

        public FakeHttpHandler()
        {
            Requests = new List<string>();
            Bodies = new List<string>();
        }

        public List<string> Requests { get; private set; }
        public List<string> Bodies { get; private set; }

        public FakeHttpHandler Respond(HttpStatusCode status, string json, Action<HttpResponseMessage> configure = null)
        {
            _responses.Enqueue(request =>
            {
                var response = new HttpResponseMessage(status) { Content = new StringContent(json ?? string.Empty, Encoding.UTF8, "application/json") };
                if (configure != null) configure(response);
                return response;
            });
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.Method + " " + request.RequestUri);
            Bodies.Add(request.Content != null ? await request.Content.ReadAsStringAsync().ConfigureAwait(false) : null);

            if (_responses.Count == 0)
            {
                throw new InvalidOperationException("No response queued for " + request.RequestUri);
            }

            return _responses.Dequeue()(request);
        }
    }

    internal sealed class StaticTokenProvider : ITokenProvider
    {
        public const string Token = "test-token-not-a-secret";
        public int Calls { get; private set; }

        public string GetAccessToken(string resource, CancellationToken cancellationToken)
        {
            Calls++;
            return Token;
        }
    }

    internal static class Snapshots
    {
        public static FlowInventoryItem Flow(string name, FlowState state, params string[] referenceNames)
        {
            var flow = new FlowInventoryItem { WorkflowId = Guid.NewGuid(), Name = name, State = state, DefinitionLoaded = true, OwnerType = "systemuser", OwnerIsDisabled = false };
            foreach (var reference in referenceNames)
            {
                flow.References.Add(new FlowReferenceUsage
                {
                    WorkflowId = flow.WorkflowId,
                    DefinitionKey = "shared_office365",
                    ApiName = "shared_office365",
                    Kind = ReferenceUsageKind.ConnectionReference,
                    ConnectionReferenceLogicalName = reference
                });
            }
            return flow;
        }

        public static ConnectionReferenceInfo Reference(string name, string connectionId, string connector = "shared_office365", ConnectionHealthState health = ConnectionHealthState.NotChecked)
        {
            return new ConnectionReferenceInfo
            {
                Id = Guid.NewGuid(),
                LogicalName = name,
                ConnectorId = "/providers/Microsoft.PowerApps/apis/" + connector,
                ConnectionId = connectionId,
                IsActive = true,
                HealthState = health
            };
        }

        public static AuditSnapshot Create(Guid organizationId, IEnumerable<FlowInventoryItem> flows, IEnumerable<ConnectionReferenceInfo> references, IEnumerable<AuditFinding> findings = null, string solution = null)
        {
            return new AuditSnapshot("Contoso Test", "https://contoso-test.crm.dynamics.com", solution == null ? "All cloud flows" : "Solution: " + solution, "1.0.0.0",
                flows.ToList(), references.ToList(), (findings ?? Enumerable.Empty<AuditFinding>()).ToList())
            {
                OrganizationId = organizationId,
                SolutionUniqueName = solution,
                ConnectionHealthChecked = true
            };
        }
    }
}
