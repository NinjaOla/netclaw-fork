// -----------------------------------------------------------------------
// <copyright file="ChatTextTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Xunit;

namespace Netclaw.Web.Tests;

public sealed class ChatTextTests
{
    [Theory]
    [InlineData("<script>alert(1)</script>", "<script")]
    [InlineData("<img src=x onerror=alert(1)>", "<img")]
    [InlineData("[go](javascript:alert(1))", "javascript:")]
    [InlineData("[go](JaVaScRiPt:alert(1))", "script:")]
    [InlineData("[go](data:text/html;base64,AAAA)", "data:")]
    [InlineData("<javascript:alert(1)>", "href=\"javascript")]
    [InlineData("[go][x]\n\n[x]: javascript:alert(1)", "javascript:")]
    [InlineData("![pixel](https://evil.example/?secret=1)", "<img")]
    [InlineData("![pixel][x]\n\n[x]: https://evil.example/p.png", "<img")]
    [InlineData("[go](/api/lifecycle/shutdown)", "href=\"/")]
    public void Hostile_markdown_is_inert(string markdown, string forbidden)
        => Assert.DoesNotContain(forbidden, SafeMarkdown.ToHtml(markdown), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Blocked_link_keeps_its_text_and_is_not_a_link()
        => Assert.Equal("<p>Press <strong>go</strong> now</p>", SafeMarkdown.ToHtml("Press [**go**](javascript:alert(1)) now").Trim());

    [Fact]
    public void Ordinary_markdown_keeps_its_structure()
    {
        var html = SafeMarkdown.ToHtml("See [docs](https://netclaw.dev).\n\n```sh\nls <dir>\n```\n\n|a|b|\n|-|-|\n|1|2|");
        Assert.Contains("href=\"https://netclaw.dev\" target=\"_blank\" rel=\"noopener noreferrer\"", html);
        Assert.Contains("ls &lt;dir&gt;", html);
        Assert.Contains("<table>", html);
    }

    [Fact]
    public void Sentences_are_the_same_for_every_delta_size()
    {
        const string reply = "I found **two** problems in `app.cs`. The first is a [null](https://x.example) check!\n" +
                             "```csharp\nvar a = 1. ToString();\n```\n1. Restart version 3.5 now. Then see https://a.example/b";
        string[] expected =
        [
            "I found two problems in app.cs.", "The first is a null check!",
            "1. Restart version 3.5 now.", "Then see link"
        ];

        foreach (var size in new[] { 1, 2, 3, 7, reply.Length })
        {
            var splitter = new SentenceSplitter();
            var spoken = reply.Chunk(size).SelectMany(chunk => splitter.Push(new string(chunk))).ToList();
            spoken.AddRange(splitter.Flush());
            Assert.Equal(expected, spoken);
        }
    }

    [Fact]
    public void A_sentence_is_ready_before_the_reply_ends_and_an_open_code_block_stays_silent()
    {
        var splitter = new SentenceSplitter();
        Assert.Equal("The build is green.", Assert.Single(splitter.Push("The build is green. Now I run")));
        Assert.Equal("Now I run", Assert.Single(splitter.Push("```sh\nrm -rf build. Done. ")));
        Assert.Empty(splitter.Flush());
    }
}
