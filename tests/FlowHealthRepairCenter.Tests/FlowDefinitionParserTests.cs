using System;
using System.Linq;
using FlowHealthRepairCenter.Core.Models;
using FlowHealthRepairCenter.Core.Parsing;
using Xunit;

namespace FlowHealthRepairCenter.Tests
{
    public class FlowDefinitionParserTests
    {
        private static readonly Guid FlowId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        [Fact]
        public void Solution_aware_definition_returns_connection_reference()
        {
            var json = @"{
              ""properties"": {
                ""connectionReferences"": {
                  ""shared_office365"": {
                    ""runtimeSource"": ""embedded"",
                    ""connection"": { ""connectionReferenceLogicalName"": ""contoso_sharedoffice365_ab12c"" },
                    ""api"": { ""name"": ""shared_office365"" }
                  }
                },
                ""definition"": {}
              },
              ""schemaVersion"": ""1.0.0.0""
            }";

            var result = FlowDefinitionParser.Parse(FlowId, json);

            Assert.True(result.Success);
            var usage = Assert.Single(result.References);
            Assert.Equal(ReferenceUsageKind.ConnectionReference, usage.Kind);
            Assert.Equal("contoso_sharedoffice365_ab12c", usage.ConnectionReferenceLogicalName);
            Assert.Equal("shared_office365", usage.ApiName);
            Assert.Equal("embedded", usage.RuntimeSource);
            Assert.Equal(FlowId, usage.WorkflowId);
        }

        [Fact]
        public void Embedded_connection_is_classified()
        {
            var json = @"{ ""properties"": { ""connectionReferences"": {
                ""shared_sharepointonline"": { ""connection"": { ""name"": ""shared-sharepointonl-0000"" }, ""api"": { ""name"": ""shared_sharepointonline"" } }
            } } }";

            var usage = FlowDefinitionParser.Parse(FlowId, json).References.Single();

            Assert.Equal(ReferenceUsageKind.EmbeddedConnection, usage.Kind);
            Assert.Equal("shared-sharepointonl-0000", usage.EmbeddedConnectionName);
            Assert.Null(usage.ConnectionReferenceLogicalName);
        }

        [Fact]
        public void Api_name_is_derived_from_key_when_absent()
        {
            var json = @"{ ""properties"": { ""connectionReferences"": {
                ""shared_office365_1"": { ""connection"": { ""connectionReferenceLogicalName"": ""contoso_o365"" } }
            } } }";

            var usage = FlowDefinitionParser.Parse(FlowId, json).References.Single();

            Assert.Equal("shared_office365", usage.ApiName);
        }

        [Fact]
        public void Flow_without_connectors_has_no_references()
        {
            var result = FlowDefinitionParser.Parse(FlowId, @"{ ""properties"": { ""definition"": {} } }");

            Assert.True(result.Success);
            Assert.Empty(result.References);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("{ not json")]
        [InlineData(@"{ ""properties"": { ""connectionReferences"": [] } }")]
        public void Invalid_definitions_fail_without_throwing(string json)
        {
            var result = FlowDefinitionParser.Parse(FlowId, json);

            Assert.False(result.Success);
            Assert.False(string.IsNullOrEmpty(result.Error));
            Assert.Empty(result.References);
        }

        [Fact]
        public void Unrecognised_entry_is_reported_as_unknown()
        {
            var json = @"{ ""properties"": { ""connectionReferences"": { ""shared_x"": { ""api"": { ""name"": ""shared_x"" } } } } }";

            var usage = FlowDefinitionParser.Parse(FlowId, json).References.Single();

            Assert.Equal(ReferenceUsageKind.Unknown, usage.Kind);
        }

        [Fact]
        public void Non_string_values_are_ignored()
        {
            var json = @"{ ""properties"": { ""connectionReferences"": {
                ""shared_x"": { ""connection"": { ""connectionReferenceLogicalName"": { ""nested"": true } }, ""api"": { ""name"": 5 } }
            } } }";

            var usage = FlowDefinitionParser.Parse(FlowId, json).References.Single();

            Assert.Equal(ReferenceUsageKind.Unknown, usage.Kind);
            Assert.Equal("shared_x", usage.ApiName);
        }
    }
}
