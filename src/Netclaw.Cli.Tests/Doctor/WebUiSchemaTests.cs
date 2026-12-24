// -----------------------------------------------------------------------
// <copyright file="WebUiSchemaTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json.Nodes;
using Json.Schema;
using Netclaw.Configuration;
using Xunit;

namespace Netclaw.Cli.Tests.Doctor;

public sealed class WebUiSchemaTests
{
    [Theory]
    [InlineData("""{"Enabled":true,"PublicOrigin":"https://a.example","Instances":{"lab":{"Url":"https://b.example","DeviceToken":"t"}}}""", true)]
    [InlineData("""{"Enabled":true,"Instance":{}}""", false)]
    [InlineData("""{"Enabled":true,"Instances":{"lab":{"Address":"https://b.example"}}}""", false)]
    public void Both_schemas_agree_on_the_web_section(string section, bool valid)
    {
        foreach (var version in new[] { 1, 2 })
        {
            var schema = JsonSchema.FromText(EmbeddedSchemaLoader.LoadConfigSchema(version)!);
            var document = JsonNode.Parse($$"""{"configVersion":{{version}},"WebUi":{{section}}}""");
            Assert.Equal(valid, schema.Evaluate(document).IsValid);
        }
    }
}
