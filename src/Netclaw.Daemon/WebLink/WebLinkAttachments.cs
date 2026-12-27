// -----------------------------------------------------------------------
// <copyright file="WebLinkAttachments.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Akka.Actor;
using Akka.Event;
using Microsoft.Extensions.AI;
using Netclaw.Actors.Protocol;
using Netclaw.Channels;
using Netclaw.Configuration;
using Netclaw.Security;
using Netclaw.Tools;

namespace Netclaw.Daemon.WebLink;

/// <summary>The files of one message. A refusal means that no file stays on the daemon.</summary>
internal sealed record WebLinkReceivedFiles(IReadOnlyList<AIContent> Contents, IReadOnlyList<string> Paths, string? Refusal);

/// <summary>
/// Moves files between a web server and the sessions. Files from the page pass the same pipeline as those of the
/// other channels.
/// </summary>
internal sealed class WebLinkAttachments(
    ISessionStorageResolver storage,
    IContentScanner scanner,
    ToolConfig tools,
    ModelCapabilities model,
    ActorSystem system,
    ILogger<WebLinkAttachments> logger)
{
    // The browser keeps a download in memory until it is complete.
    public const long MaxReadBytes = 100L * 1024 * 1024;

    // SessionRegistry gives this audience to each local message.
    private const TrustAudience Audience = TrustAudience.Personal;

    private readonly ILoggingAdapter _pipelineLog = Logging.GetLogger(system, "web-link");

    public async Task<WebLinkReceivedFiles> ReceiveAsync(
        string sessionId,
        IReadOnlyList<WebLinkAttachment> files,
        Func<string, CancellationToken, IAsyncEnumerable<byte[]>> read)
    {
        var policy = ToolAudienceProfileDefaults.GetResolvedProfile(tools.AudienceProfiles, Audience).ChannelAttachments
                     ?? ChannelAttachmentPolicy.Empty;
        if (files.Count == 0)
            return Refused("The message has no files.");
        if (files.Count > policy.MaxFilesPerMessage)
            return Refused($"A message can have at most {policy.MaxFilesPerMessage} files.");

        var layout = storage.Resolve(new SessionId(sessionId));
        var inbox = SessionDirectoryHelper.GetOrCreateInboxDirectory(layout);
        var staging = SessionDirectoryHelper.GetOrCreateAttachmentStagingDirectory(layout);
        var accepted = new List<AttachmentIngestOutcome.Accepted>();
        var refusals = new List<string>();
        try
        {
            foreach (var file in files)
            {
                var outcome = await AttachmentIngressPipeline.IngestAsync(
                    new AttachmentIngressRequest(file.Name, file.MimeType, file.Size),
                    Audience, policy, model.InputModalities.HasFlag(ModelModality.Image), inbox, staging,
                    WebLinkContract.FileTimeout, scanner, _pipelineLog,
                    (folder, maxBytes, cancellationToken) => StageAsync(file, read, folder, maxBytes, cancellationToken),
                    CancellationToken.None);
                if (outcome is AttachmentIngestOutcome.Accepted item)
                    accepted.Add(item);
                else if (outcome is AttachmentIngestOutcome.Rejected rejected)
                    refusals.Add(rejected.UserFacingReason);
            }
        }
        catch
        {
            Delete(accepted.Select(item => item.InboxPath));
            throw;
        }

        if (refusals.Count > 0)
        {
            Delete(accepted.Select(item => item.InboxPath));
            return Refused(string.Join(' ', refusals));
        }

        var contents = new List<AIContent> { new TextContent(string.Join('\n', accepted.Select(item => item.Line))) };
        contents.AddRange(accepted.Select(item => item.Inline).OfType<DataContent>());
        return new WebLinkReceivedFiles(contents, accepted.Select(item => item.InboxPath).ToList(), null);
    }

    public void Discard(WebLinkReceivedFiles files) => Delete(files.Paths);

    public async Task<WebLinkFileChunk> ReadAsync(
        NamedWebLink link, string sessionId, IReadOnlyCollection<string> sentFiles, string path, long offset)
    {
        var folder = storage.Resolve(new SessionId(sessionId)).SessionDirectory.Value;
        if (WebLinkPolicy.RefuseFileRead(link, sentFiles, path, folder) is { } refusal)
            return new WebLinkFileChunk(null, 0, refusal);

        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaxReadBytes)
                return new WebLinkFileChunk(null, 0, $"The file is larger than {AttachmentIngressFormatting.FormatBytes(MaxReadBytes)}. Copy it from the daemon host.");
            if (offset < 0 || offset > file.Length)
                return new WebLinkFileChunk(null, 0, "The file changed during the download. Try again.");

            file.Position = offset;
            var data = new byte[Math.Min(WebLinkContract.FileChunkBytes, file.Length - offset)];
            var count = await file.ReadAtLeastAsync(data, data.Length, throwOnEndOfStream: false);
            return new WebLinkFileChunk(count == data.Length ? data : data[..count], file.Length, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Web chat link {Link} could not read the attached file {Path}.", link.Name, path);
            return new WebLinkFileChunk(
                null, 0, ex is FileNotFoundException or DirectoryNotFoundException ? "The file does not exist now." : "The daemon could not read the file.");
        }
    }

    private async Task<AttachmentDownloadResult> StageAsync(
        WebLinkAttachment file,
        Func<string, CancellationToken, IAsyncEnumerable<byte[]>> read,
        string folder,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, $".download.{Guid.NewGuid():N}.tmp");
        // This also stops the web server when the file is too large.
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            long total = 0;
            await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await foreach (var part in read(file.Id, transfer.Token).WithCancellation(transfer.Token))
                {
                    total += part.Length;
                    if (total > maxBytes)
                        throw new AttachmentTooLargeException(total, maxBytes);
                    await target.WriteAsync(part, transfer.Token);
                }
            }

            // A page that closes can end the stream early. A part of a file must not look like the file.
            return total == file.Size
                ? new AttachmentDownloadResult(path, total)
                : throw new IOException($"The web server sent {total} of {file.Size} bytes.");
        }
        catch
        {
            await transfer.CancelAsync();
            AttachmentStagingCleanup.TryDelete(path, logger);
            throw;
        }
    }

    private void Delete(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            AttachmentStagingCleanup.TryDelete(path, logger);
    }

    private static WebLinkReceivedFiles Refused(string reason) => new([], [], reason);
}
