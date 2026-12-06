using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using FlowHealthRepairCenter.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FlowHealthRepairCenter.Core.Parsing
{
    public sealed class FlowParseResult
    {
        private FlowParseResult(bool success, string error, IReadOnlyList<FlowReferenceUsage> references, IReadOnlyList<Guid> childFlowIds)
        {
            Success = success;
            Error = error;
            References = references;
            ChildFlowIds = childFlowIds ?? new List<Guid>();
            TriggerConditions = new List<string>();
        }

        public bool Success { get; private set; }
        public string Error { get; private set; }
        public IReadOnlyList<FlowReferenceUsage> References { get; private set; }

        /// <summary>Workflow ids of child flows called with the "Run a Child Flow" action.</summary>
        public IReadOnlyList<Guid> ChildFlowIds { get; private set; }

        /// <summary>The Dataverse row trigger, or null when the flow has another kind of trigger.</summary>
        public DataverseTriggerInfo DataverseTrigger { get; internal set; }

        /// <summary>Trigger condition expressions of every trigger.</summary>
        public IReadOnlyList<string> TriggerConditions { get; internal set; }

        public static FlowParseResult Succeeded(IReadOnlyList<FlowReferenceUsage> references, IReadOnlyList<Guid> childFlowIds = null)
        {
            return new FlowParseResult(true, null, references, childFlowIds);
        }

        public static FlowParseResult Failed(string error)
        {
            return new FlowParseResult(false, error, new List<FlowReferenceUsage>(), null);
        }
    }

    /// <summary>
    /// Reads the connector bindings from a cloud flow definition (workflow.clientdata).
    /// Read-only and tolerant: unknown shapes are reported, never "fixed".
    /// </summary>
    /// <remarks>
    /// Typical solution-aware shape:
    /// <code>
    /// {
    ///   "properties": {
    ///     "connectionReferences": {
    ///       "shared_office365": {
    ///         "runtimeSource": "embedded",
    ///         "connection": { "connectionReferenceLogicalName": "prefix_sharedoffice365_abc12" },
    ///         "api": { "name": "shared_office365" }
    ///       }
    ///     },
    ///     "definition": { ... }
    ///   },
    ///   "schemaVersion": "1.0.0.0"
    /// }
    /// </code>
    /// Older or non-solution flows may instead embed "connection": { "name": "..." } or "connectionName".
    /// </remarks>
    public static class FlowDefinitionParser
    {
        private static readonly Regex TrailingIndex = new Regex(@"_\d+$", RegexOptions.Compiled);

        public static FlowParseResult Parse(Guid workflowId, string clientData)
        {
            if (string.IsNullOrWhiteSpace(clientData))
            {
                return FlowParseResult.Failed("The flow definition (clientdata) is empty or could not be read.");
            }

            JObject root;
            try
            {
                root = JObject.Parse(clientData);
            }
            catch (JsonException ex)
            {
                return FlowParseResult.Failed("The flow definition is not valid JSON: " + ex.Message);
            }

            var properties = root["properties"] as JObject;
            var referencesToken = properties != null ? properties["connectionReferences"] : root["connectionReferences"];

            var results = new List<FlowReferenceUsage>();
            var definition = properties != null ? properties["definition"] : root["definition"];
            var childFlows = FindChildFlows(definition);
            var triggers = definition != null ? definition["triggers"] as JObject : null;
            var dataverseTrigger = FindDataverseTrigger(triggers);
            var conditions = FindTriggerConditions(triggers);

            // A flow that only uses built-in actions (Recurrence, HTTP, Compose...) has no connector entries.
            if (referencesToken == null || referencesToken.Type == JTokenType.Null)
            {
                return WithTriggers(FlowParseResult.Succeeded(results, childFlows), dataverseTrigger, conditions);
            }

            var references = referencesToken as JObject;
            if (references == null)
            {
                return FlowParseResult.Failed("properties.connectionReferences has an unexpected format (" + referencesToken.Type + ").");
            }

            foreach (var property in references.Properties())
            {
                var entry = property.Value as JObject;
                if (entry == null)
                {
                    continue;
                }

                var usage = new FlowReferenceUsage
                {
                    WorkflowId = workflowId,
                    DefinitionKey = property.Name,
                    RuntimeSource = AsString(entry["runtimeSource"]),
                    ApiName = AsString(entry.SelectToken("api.name"))
                              ?? AsString(entry["apiName"])
                              ?? DeriveApiName(property.Name)
                };

                var referenceName = AsString(entry.SelectToken("connection.connectionReferenceLogicalName"))
                                    ?? AsString(entry["connectionReferenceLogicalName"]);

                if (!string.IsNullOrWhiteSpace(referenceName))
                {
                    usage.Kind = ReferenceUsageKind.ConnectionReference;
                    usage.ConnectionReferenceLogicalName = referenceName.Trim();
                }
                else
                {
                    var embedded = AsString(entry.SelectToken("connection.name"))
                                   ?? AsString(entry["connectionName"]);

                    if (!string.IsNullOrWhiteSpace(embedded))
                    {
                        usage.Kind = ReferenceUsageKind.EmbeddedConnection;
                        usage.EmbeddedConnectionName = embedded.Trim();
                    }
                    else
                    {
                        usage.Kind = ReferenceUsageKind.Unknown;
                    }
                }

                results.Add(usage);
            }

            return WithTriggers(FlowParseResult.Succeeded(results, childFlows), dataverseTrigger, conditions);
        }

        private static FlowParseResult WithTriggers(FlowParseResult result, DataverseTriggerInfo trigger, IReadOnlyList<string> conditions)
        {
            result.DataverseTrigger = trigger;
            result.TriggerConditions = conditions;
            return result;
        }

        /// <summary>
        /// Finds the Dataverse "When a row is added, modified or deleted" trigger: an
        /// OpenApiConnectionWebhook trigger on the shared_commondataserviceforapps connector whose
        /// parameters carry "subscriptionRequest/..." values.
        /// </summary>
        internal static DataverseTriggerInfo FindDataverseTrigger(JObject triggers)
        {
            if (triggers == null)
            {
                return null;
            }

            foreach (var property in triggers.Properties())
            {
                var trigger = property.Value as JObject;
                if (trigger == null)
                {
                    continue;
                }

                var inputs = trigger["inputs"] as JObject;
                var parameters = inputs != null ? inputs["parameters"] as JObject : null;
                if (parameters == null)
                {
                    continue;
                }

                var apiId = (AsString(inputs.SelectToken("host.apiId")) ?? AsString(inputs.SelectToken("host.connectionName")) ?? string.Empty).ToLowerInvariant();
                var table = AsString(parameters["subscriptionRequest/entityname"]);
                if (table == null || (apiId.Length > 0 && !apiId.Contains("commondataserviceforapps")))
                {
                    continue;
                }

                return new DataverseTriggerInfo
                {
                    TriggerName = property.Name,
                    TableName = table.Trim(),
                    Message = AsInt(parameters["subscriptionRequest/message"]),
                    Scope = AsInt(parameters["subscriptionRequest/scope"]),
                    FilteringAttributes = AsString(parameters["subscriptionRequest/filteringattributes"]),
                    FilterExpression = AsString(parameters["subscriptionRequest/filterexpression"])
                };
            }

            return null;
        }

        /// <summary>Reads "conditions": [ { "expression": "@..." } ] from every trigger.</summary>
        internal static IReadOnlyList<string> FindTriggerConditions(JObject triggers)
        {
            var found = new List<string>();
            if (triggers == null)
            {
                return found;
            }

            foreach (var property in triggers.Properties())
            {
                var conditions = property.Value is JObject ? property.Value["conditions"] as JArray : null;
                if (conditions == null)
                {
                    continue;
                }

                foreach (var condition in conditions.OfType<JObject>())
                {
                    var expression = AsString(condition["expression"]);
                    if (expression != null)
                    {
                        found.Add(expression.Trim());
                    }
                }
            }

            return found;
        }

        private static readonly Regex AlwaysFalse = new Regex(
            @"^@\s*(false|equals\(\s*(1\s*,\s*2|2\s*,\s*1|true\s*,\s*false|false\s*,\s*true)\s*\)|not\(\s*true\s*\))\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>True for trigger conditions that can never be true (for example "@false" or "@equals(1,2)").</summary>
        public static bool IsAlwaysFalse(string expression)
        {
            return !string.IsNullOrWhiteSpace(expression) && AlwaysFalse.IsMatch(expression.Trim());
        }

        private static int? AsInt(JToken token)
        {
            if (token == null)
            {
                return null;
            }

            if (token.Type == JTokenType.Integer)
            {
                return token.Value<int>();
            }

            int value;
            return token.Type == JTokenType.String && int.TryParse(token.Value<string>(), out value) ? value : (int?)null;
        }

        /// <summary>
        /// Finds "Run a Child Flow" actions: objects with "type": "Workflow" whose
        /// inputs.host.workflowReferenceName is the child's workflow id. Searches nested scopes,
        /// conditions, switches and loops.
        /// </summary>
        internal static IReadOnlyList<Guid> FindChildFlows(JToken definition)
        {
            var found = new List<Guid>();
            var container = definition as JContainer;
            if (container == null)
            {
                return found;
            }

            foreach (var obj in container.DescendantsAndSelf().OfType<JObject>())
            {
                if (!string.Equals(AsString(obj["type"]), "Workflow", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Guid id;
                if (Guid.TryParse(AsString(obj.SelectToken("inputs.host.workflowReferenceName")), out id) && !found.Contains(id))
                {
                    found.Add(id);
                }
            }

            return found;
        }

        /// <summary>"shared_office365_1" -> "shared_office365". Only used when the api name is absent.</summary>
        internal static string DeriveApiName(string definitionKey)
        {
            if (string.IsNullOrWhiteSpace(definitionKey))
            {
                return null;
            }

            return TrailingIndex.Replace(definitionKey.Trim(), string.Empty);
        }

        private static string AsString(JToken token)
        {
            if (token == null || token.Type != JTokenType.String)
            {
                return null;
            }

            var value = token.Value<string>();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }
}
