// -----------------------------------------------------------------------
// <copyright file="WebServerConfigTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.Tests.Utilities;
using Xunit;

namespace Netclaw.Web.Tests;

public sealed class WebServerConfigTests : IDisposable
{
    private readonly DisposableTempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"DaemonListen":"https://0.0.0.0:5443","DaemonUrl":"https://10.0.0.5:5443"}""")]
    [InlineData("""{"Listen":"http://0.0.0.0:5280","Access":{"Mode":"proxy","PublicOrigin":"https://chat.example.com","TrustedProxies":["10.0.0.2","172.16.0.0/12"]}}""")]
    [InlineData("""{"Listen":"http://10.0.0.5:5280","Access":{"Mode":"trusted-network","AllowedNetworks":["10.0.0.0/24"]}}""")]
    [InlineData("""{"Access":{"Mode":"proxy","PublicOrigin":"https://chat.example.com","TrustedProxies":["10.0.0.2"],"AllowedNetworks":["10.0.0.0/24"]}}""")]
    [InlineData("""{"Voice":{"SpeechToText":{"Provider":"browser"},"TextToSpeech":{"Provider":"openai-compatible","Endpoint":"http://tts:8000/v1","ModelId":"m","ApiKey":"k"}}}""")]
    public void Valid_settings_load(string json) => Assert.Equal(_dir.Path, Load(json).Home);

    [Fact]
    public void Missing_file_gives_a_loopback_page_and_no_daemon_listener()
    {
        var config = WebServerConfig.Load(_dir.Path);
        Assert.Equal((PageAccessModes.Loopback, "http://127.0.0.1:5280", null), (config.Access.Mode, config.Listen, config.DaemonListen));
    }

    [Theory]
    [InlineData("""{"Title":" "}""", "Title")]
    [InlineData("""{"Title":"two\nlines"}""", "Title")]
    [InlineData("""{"Title":"A title that is much too long for the sidebar and for the browser tab"}""", "Title")]
    [InlineData("""{"Listen":"http://localhost:5280"}""", "Listen")]
    [InlineData("""{"Listen":"https://127.0.0.1:5280"}""", "Listen")]
    [InlineData("""{"Listen":"http://0.0.0.0:5280"}""", "Access.Mode")]
    [InlineData("""{"DaemonListen":"http://0.0.0.0:5443"}""", "DaemonListen")]
    [InlineData("""{"DaemonListen":"https://0.0.0.0:5280"}""", "different ports")]
    [InlineData("""{"DaemonUrl":"http://10.0.0.5:5443"}""", "DaemonUrl")]
    [InlineData("""{"Access":{"Mode":"open"}}""", "Access.Mode")]
    [InlineData("""{"Access":{"Mode":"trusted-network"}}""", "Access.AllowedNetworks")]
    [InlineData("""{"Access":{"Mode":"trusted-network","AllowedNetworks":["lan"]}}""", "'lan'")]
    [InlineData("""{"Access":{"Mode":"trusted-network","AllowedNetworks":["10.0.0.0/24"],"PublicOrigin":"chat"}}""", "Access.PublicOrigin")]
    [InlineData("""{"Access":{"Mode":"trusted-network","AllowedNetworks":["10.0.0.0/24"],"TrustedProxies":["10.0.0.2"]}}""", "Access.TrustedProxies")]
    [InlineData("""{"Access":{"AllowedNetworks":["10.0.0.0/24"]}}""", "Access.AllowedNetworks")]
    [InlineData("""{"Access":{"Mode":"proxy","PublicOrigin":"https://chat.example.com/"}}""", "Access.PublicOrigin")]
    [InlineData("""{"Access":{"Mode":"proxy","PublicOrigin":"https://chat.example.com"}}""", "Access.TrustedProxies")]
    [InlineData("""{"Access":{"Mode":"proxy","PublicOrigin":"https://chat.example.com","TrustedProxies":["proxy.lan"]}}""", "proxy.lan")]
    [InlineData("""{"Acces":{"Mode":"proxy"}}""", "Acces")]
    [InlineData("""{"Home":"/elsewhere"}""", "NETCLAW_WEB_HOME")]
    [InlineData("""{"Listen":""", "netclaw-web.json")]
    [InlineData("""{"Voice":{"SpeechToText":{"Provider":"whisper"}}}""", "Voice.SpeechToText.Provider")]
    [InlineData("""{"Voice":{"SpeechToText":{"Provider":"openai-compatible","ModelId":"m"}}}""", "Voice.SpeechToText.Endpoint")]
    [InlineData("""{"Voice":{"TextToSpeech":{"Provider":"openai-compatible","Endpoint":"http://tts:8000/v1"}}}""", "Voice.TextToSpeech.ModelId")]
    public void Invalid_settings_name_the_setting(string json, string expected)
        => Assert.Contains(expected, Assert.Throws<InvalidDataException>(() => Load(json)).Message);

    private WebServerConfig Load(string json)
    {
        File.WriteAllText(Path.Combine(_dir.Path, WebServerConfig.FileName), json);
        return WebServerConfig.Load(_dir.Path);
    }
}
