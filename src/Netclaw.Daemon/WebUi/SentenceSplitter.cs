// -----------------------------------------------------------------------
// <copyright file="SentenceSplitter.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;
using System.Text.RegularExpressions;

namespace Netclaw.Daemon.WebUi;

/// <summary>
/// Cuts streamed reply text into sentences for speech. It drops code blocks and Markdown marks.
/// </summary>
internal sealed partial class SentenceSplitter
{
    private const string Fence = "```";
    private const int MinSentence = 12;
    private const int MaxSentence = 400;

    private readonly StringBuilder _buffer = new();
    private bool _inFence;

    /// <summary>Adds streamed text and returns each sentence that is now complete.</summary>
    public IReadOnlyList<string> Push(string text)
    {
        _buffer.Append(text);
        var sentences = new List<string>();
        while (TryTake(out var raw))
            AddSpoken(raw, sentences);
        return sentences;
    }

    /// <summary>Returns the rest at the end of a text segment.</summary>
    public IReadOnlyList<string> Flush()
    {
        var sentences = new List<string>();
        if (!_inFence)
            AddSpoken(_buffer.ToString(), sentences);
        Clear();
        return sentences;
    }

    public void Clear()
    {
        _buffer.Clear();
        _inFence = false;
    }

    private bool TryTake(out string raw)
    {
        raw = string.Empty;
        var text = _buffer.ToString();
        var fence = text.IndexOf(Fence, StringComparison.Ordinal);
        if (_inFence)
        {
            if (fence < 0)
            {
                // Keep two characters: a closing fence can arrive in pieces.
                if (_buffer.Length > 2)
                    _buffer.Remove(0, _buffer.Length - 2);
                return false;
            }

            _buffer.Remove(0, fence + Fence.Length);
            _inFence = false;
            return true;
        }

        var speakable = fence < 0 ? text : text[..fence];
        var end = FindEnd(speakable);
        if (end > 0)
        {
            raw = speakable[..end];
            _buffer.Remove(0, end);
            return true;
        }

        if (fence < 0)
            return false;

        raw = speakable;
        _buffer.Remove(0, fence + Fence.Length);
        _inFence = true;
        return true;
    }

    private static int FindEnd(string text)
    {
        foreach (Match match in SentenceEnd().Matches(text))
        {
            var end = match.Index + match.Length;
            // A short piece such as "1." or "Dr." is not a sentence. A line end always is.
            if (end >= MinSentence || match.Value.Contains('\n', StringComparison.Ordinal))
                return end;
        }

        if (text.Length <= MaxSentence)
            return 0;
        var space = text.AsSpan(0, MaxSentence).LastIndexOf(' ');
        return space > 0 ? space + 1 : MaxSentence;
    }

    private static void AddSpoken(string raw, List<string> sentences)
    {
        var text = MarkdownLink().Replace(raw, "$1");
        text = Url().Replace(text, "link");
        text = Marks().Replace(text, string.Empty);
        text = text.Replace('|', ' ').Trim();
        if (text.Any(char.IsLetterOrDigit))
            sentences.Add(text);
    }

    [GeneratedRegex(@"[.!?…][""')\]*_]*\s|\n|[。！？]")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex Url();

    [GeneratedRegex(@"^\s*(#{1,6}|>|[-+*])\s+|[*`~]|(?<!\w)_|_(?!\w)", RegexOptions.Multiline)]
    private static partial Regex Marks();
}
