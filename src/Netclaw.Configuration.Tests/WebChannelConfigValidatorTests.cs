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
    [InlineData("""{"WebChannel":{"Enabled":false,"Url":"http://10.0.0.5"}}""")]
    [InlineData($$$"""{"WebChannel":{"Enabled":true,"Url":"https://10.0.0.5:5443","CertificateFingerprint":"{{{Pin}}}","Token":"t"}}""")]
    public void Valid_configuration_passes(string json) => Assert.Null(WebChannelConfigValidator.Check(Bind(json)));

    [Theory]
    [InlineData("http://10.0.0.5:5443", Pin, "t", "WebChannel.Url")]
    [InlineData("http://127.0.0.1:5443", Pin, "t", "WebChannel.Url")]
    [InlineData("https://10.0.0.5:5443/x", Pin, "t", "WebChannel.Url")]
    [InlineData("https://user@10.0.0.5:5443", Pin, "t", "WebChannel.Url")]
    [InlineData("https://10.0.0.5:5443", "", "t", "WebChannel.CertificateFingerprint")]
    [InlineData("https://10.0.0.5:5443", "0123", "t", "WebChannel.CertificateFingerprint")]
    [InlineData("https://10.0.0.5:5443", "z123456789abcdef0123456789ABCDEF0123456789abcdef0123456789ABCDEF", "t", "WebChannel.CertificateFingerprint")]
    [InlineData("https://10.0.0.5:5443", Pin, "", "WebChannel.Token")]
    public void Invalid_configuration_names_the_setting(string url, string pin, string token, string setting)
    {
        var error = WebChannelConfigValidator.Check(Bind(
            $$$"""{"WebChannel":{"Enabled":true,"Url":"{{{url}}}","CertificateFingerprint":"{{{pin}}}","Token":"{{{token}}}"}}"""));
        Assert.StartsWith(setting, error);
    }

    [Fact]
    public void Approvals_are_off_by_default() => Assert.False(new WebChannelConfig().AllowApprovals);

    private static IConfiguration Bind(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();
}
