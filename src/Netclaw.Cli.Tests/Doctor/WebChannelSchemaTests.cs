// -----------------------------------------------------------------------
// <copyright file="WebChannelSchemaTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json.Nodes;
using Json.Schema;
using Netclaw.Configuration;
using Xunit;

namespace Netclaw.Cli.Tests.Doctor;

public sealed class WebChannelSchemaTests
{
    [Theory]
    [InlineData("""{"Links":{"home":{"Enabled":true,"Url":"https://10.0.0.5:5443","CertificateFingerprint":"ab","AllowApprovals":true,"AllowProviders":true,"AllowHostSettings":true,"AllowConfiguration":true,"AllowLocalChats":true,"AllowAttachments":false}}}""", true)]
    [InlineData("""{"Links":{"home":{"Enabled":true,"AllowApproval":true}}}""", false)]
    [InlineData("""{"Enabled":true}""", false)]
    public void Schema_checks_the_section(string section, bool valid)
    {
        const int version = EmbeddedSchemaLoader.CurrentSchemaVersion;
        var schema = JsonSchema.FromText(EmbeddedSchemaLoader.LoadConfigSchema(version)!);
        var document = JsonNode.Parse($$"""{"configVersion":{{version}},"WebChannel":{{section}}}""");
        Assert.Equal(valid, schema.Evaluate(document).IsValid);
    }
}
