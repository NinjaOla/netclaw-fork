// -----------------------------------------------------------------------
// <copyright file="WebUiConfigValidatorTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Netclaw.Configuration.Tests;

public sealed class WebUiConfigValidatorTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"WebUi":{"Enabled":true}}""")]
    [InlineData("""{"WebUi":{"Enabled":false},"Daemon":{"ExposureMode":"tailscale-funnel"}}""")]
    [InlineData("""{"WebUi":{"Enabled":true,"PublicOrigin":"https://chat.example.com"},"Daemon":{"ExposureMode":"reverse-proxy"}}""")]
    [InlineData("""{"WebUi":{"Enabled":true,"Instances":{"lab":{"Url":"http://127.0.0.1:5299"}}}}""")]
    [InlineData("""{"WebUi":{"Enabled":true,"Instances":{"lab":{"Url":"https://lab.example.com","DeviceToken":"t"}}}}""")]
    [InlineData("""{"Voice":{"SpeechToText":{"Provider":"browser"},"TextToSpeech":{"Provider":"openai-compatible","Endpoint":"http://tts:8000/v1","ModelId":"m"}}}""")]
    public void Valid_configuration_passes(string json) => Assert.Null(WebUiConfigValidator.Check(Bind(json)));

    [Theory]
    [InlineData("""{"WebUi":{"Enabled":true},"Daemon":{"ExposureMode":"tailscale-funnel"}}""", "Daemon.ExposureMode")]
    [InlineData("""{"WebUi":{"Enabled":true},"Daemon":{"ExposureMode":"reverse-proxy"}}""", "WebUi.PublicOrigin")]
    [InlineData("""{"WebUi":{"Enabled":true,"PublicOrigin":"http://chat.example.com"},"Daemon":{"ExposureMode":"reverse-proxy"}}""", "WebUi.PublicOrigin")]
    [InlineData("""{"WebUi":{"Enabled":true,"PublicOrigin":"https://chat.example.com/"},"Daemon":{"ExposureMode":"reverse-proxy"}}""", "WebUi.PublicOrigin")]
    [InlineData("""{"WebUi":{"Enabled":true,"Instances":{"lab":{"Url":"http://10.0.0.8:5199","DeviceToken":"t"}}}}""", "WebUi.Instances.lab.Url")]
    [InlineData("""{"WebUi":{"Enabled":true,"Instances":{"lab":{"Url":"https://lab.example.com"}}}}""", "WebUi.Instances.lab.DeviceToken")]
    [InlineData("""{"WebUi":{"Enabled":true,"Instances":{"lab":{"Url":"https://lab.example.com/x","DeviceToken":"t"}}}}""", "WebUi.Instances.lab.Url")]
    [InlineData("""{"WebUi":{"Enabled":true,"Instances":{"Home":{"Url":"http://127.0.0.1:5299"}}}}""", "'home'")]
    [InlineData("""{"Voice":{"SpeechToText":{"Provider":"whisper"}}}""", "Voice.SpeechToText.Provider")]
    [InlineData("""{"Voice":{"SpeechToText":{"Provider":"openai-compatible","ModelId":"m"}}}""", "Voice.SpeechToText.Endpoint")]
    [InlineData("""{"Voice":{"TextToSpeech":{"Provider":"openai-compatible","Endpoint":"http://tts:8000/v1"}}}""", "Voice.TextToSpeech.ModelId")]
    public void Invalid_configuration_names_the_setting(string json, string setting)
        => Assert.Contains(setting, WebUiConfigValidator.Check(Bind(json)));

    private static IConfiguration Bind(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();
}
