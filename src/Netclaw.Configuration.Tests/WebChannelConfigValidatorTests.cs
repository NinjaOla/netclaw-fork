// -----------------------------------------------------------------------
// <copyright file="WebChannelConfigValidatorTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Netclaw.Configuration.Tests;

public sealed class WebChannelConfigValidatorTests
{
    private const string Pin = "0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789ABCDEF";

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"WebChannel":{"Links":{"home":{"Enabled":false,"Url":"http://10.0.0.5"},"rest":{"Token":"t"} } }}""")]
    [InlineData($$$"""{"WebChannel":{"Links":{"home-2":{"Enabled":true,"Url":"https://10.0.0.5:5443","CertificateFingerprint":"{{{Pin}}}","Token":"t"} } }}""")]
    public void Valid_configuration_passes(string json) => Assert.Null(WebChannelConfigValidator.Check(Bind(json)));

    [Theory]
    [InlineData("http://10.0.0.5:5443", Pin, "t", "WebChannel.Links.home.Url")]
    [InlineData("http://127.0.0.1:5443", Pin, "t", "WebChannel.Links.home.Url")]
    [InlineData("https://10.0.0.5:5443/x", Pin, "t", "WebChannel.Links.home.Url")]
    [InlineData("https://user@10.0.0.5:5443", Pin, "t", "WebChannel.Links.home.Url")]
    [InlineData("https://10.0.0.5:5443", "", "t", "WebChannel.Links.home.CertificateFingerprint")]
    [InlineData("https://10.0.0.5:5443", "0123", "t", "WebChannel.Links.home.CertificateFingerprint")]
    [InlineData("https://10.0.0.5:5443", "z123456789abcdef0123456789ABCDEF0123456789abcdef0123456789ABCDEF", "t", "WebChannel.Links.home.CertificateFingerprint")]
    [InlineData("https://10.0.0.5:5443", Pin, "", "WebChannel.Links.home.Token")]
    public void Invalid_configuration_names_the_setting(string url, string pin, string token, string setting)
    {
        var error = WebChannelConfigValidator.Check(Bind(
            $$$"""{"WebChannel":{"Links":{"home":{"Enabled":true,"Url":"{{{url}}}","CertificateFingerprint":"{{{pin}}}","Token":"{{{token}}}"} } }}"""));
        Assert.StartsWith(setting, error);
    }

    [Theory]
    [InlineData("Home")]
    [InlineData("-home")]
    [InlineData("my home")]
    [InlineData("home/2")]
    [InlineData("a23456789012345678901234567890123")]
    public void Name_that_a_sender_or_a_chat_id_cannot_hold_is_refused(string name)
        => Assert.StartsWith($"'{name}' in WebChannel.Links", WebChannelConfigValidator.Check(Bind(
            $$$"""{"WebChannel":{"Links":{"{{{name}}}":{"Enabled":true,"Url":"https://10.0.0.5:5443","CertificateFingerprint":"{{{Pin}}}","Token":"t"} } }}""")));

    [Theory]
    [InlineData("""{"WebChannel":{"Enabled":true,"Url":"https://10.0.0.5:5443"}}""")]
    [InlineData("""{"webchannel":{"links":{},"token":"t"}}""")]
    public void Link_without_a_name_is_refused_and_not_ignored(string json)
        => Assert.Contains("WebChannel.Links.<name>", WebChannelConfigValidator.Check(Bind(json)));

    [Fact]
    public void Only_attachments_are_on_by_default()
    {
        var link = new WebLinkConfig();
        Assert.Equal((false, false, false, false),
            (link.AllowApprovals, link.AllowConfiguration, link.AllowProviders || link.AllowHostSettings, link.AllowLocalChats));
        Assert.True(link.AllowAttachments);
    }

    private static IConfiguration Bind(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();
}
