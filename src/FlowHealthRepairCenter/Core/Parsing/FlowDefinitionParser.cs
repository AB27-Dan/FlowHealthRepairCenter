using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using FlowHealthRepairCenter.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FlowHealthRepairCenter.Core.Parsing
{
    public sealed class FlowParseResult
    {
        private FlowParseResult(bool success, string error, IReadOnlyList<FlowReferenceUsage> references)
        {
            Success = success;
            Error = error;
            References = references;
        }

        public bool Success { get; private set; }
        public string Error { get; private set; }
        public IReadOnlyList<FlowReferenceUsage> References { get; private set; }

        public static FlowParseResult Succeeded(IReadOnlyList<FlowReferenceUsage> references)
        {
            return new FlowParseResult(true, null, references);
        }

        public static FlowParseResult Failed(string error)
        {
            return new FlowParseResult(false, error, new List<FlowReferenceUsage>());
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

            // A flow that only uses built-in actions (Recurrence, HTTP, Compose...) has no connector entries.
            if (referencesToken == null || referencesToken.Type == JTokenType.Null)
            {
                return FlowParseResult.Succeeded(results);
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

            return FlowParseResult.Succeeded(results);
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
