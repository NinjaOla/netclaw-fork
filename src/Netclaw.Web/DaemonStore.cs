// -----------------------------------------------------------------------
// <copyright file="DaemonStore.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Netclaw.Configuration;

namespace Netclaw.Web;

/// <param name="Name">The display name. It is unique without regard to case.</param>
/// <param name="TokenHash">SHA-256 of the token. The token has 256 random bits, so the hash needs no salt.</param>
/// <param name="CreatedAt">The time of the join.</param>
internal sealed record EnrolledDaemon(string Name, string TokenHash, DateTimeOffset CreatedAt);

/// <summary>The joined daemons, in <c>daemons.json</c>. The file never holds a token.</summary>
internal sealed partial class DaemonStore
{
    public const string FileName = "daemons.json";

    private readonly string _path;
    private readonly Lock _lock = new();
    private volatile IReadOnlyList<EnrolledDaemon> _daemons;

    /// <summary>Throws <see cref="InvalidDataException"/> for a damaged file, because an empty list would hide the loss.</summary>
    public DaemonStore(string home)
    {
        _path = Path.Combine(home, FileName);
        _daemons = Read(_path);
    }

    /// <summary>Sorted by name.</summary>
    public IReadOnlyList<EnrolledDaemon> Daemons => _daemons;

    public static bool IsValidName([NotNullWhen(true)] string? name) => name is not null && NamePattern().IsMatch(name);

    public EnrolledDaemon? FindByName(string name)
        => _daemons.FirstOrDefault(daemon => string.Equals(daemon.Name, name, StringComparison.OrdinalIgnoreCase));

    public EnrolledDaemon? FindByToken(string token)
    {
        var hash = Hash(token);
        return _daemons.FirstOrDefault(daemon => CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(daemon.TokenHash), Encoding.ASCII.GetBytes(hash)));
    }

    /// <summary>Adds a daemon and returns its token, or null when the name is in use.</summary>
    public string? Add(string name, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (FindByName(name) is not null)
                return null;
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            Save([.. _daemons, new EnrolledDaemon(name, Hash(token), now)]);
            return token;
        }
    }

    public bool Remove(EnrolledDaemon daemon)
    {
        lock (_lock)
        {
            var rest = _daemons.Where(entry => entry.TokenHash != daemon.TokenHash).ToList();
            if (rest.Count == _daemons.Count)
                return false;
            Save(rest);
            return true;
        }
    }

    // The file changes first. If the write fails, the memory state still agrees with the disk.
    private void Save(IEnumerable<EnrolledDaemon> daemons)
    {
        var sorted = daemons.OrderBy(daemon => daemon.Name, StringComparer.OrdinalIgnoreCase).ToList();
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(sorted, JsonSerializerOptions.Web), AtomicFile.HardenOwnerOnly);
        _daemons = sorted;
    }

    private static IReadOnlyList<EnrolledDaemon> Read(string path)
    {
        if (!File.Exists(path))
            return [];
        try
        {
            var daemons = JsonSerializer.Deserialize<List<EnrolledDaemon?>>(File.ReadAllText(path), JsonSerializerOptions.Web);
            if (daemons is not null
                && daemons.All(daemon => daemon is not null
                                         && IsValidName(daemon.Name)
                                         && WebChannelConfigValidator.IsFingerprint(daemon.TokenHash)))
                return daemons.Select(daemon => daemon!).ToList();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(Damaged(path), ex);
        }

        throw new InvalidDataException(Damaged(path));
    }

    private static string Damaged(string path)
        => $"The daemon list {path} is damaged. Restore it from a backup, or delete it and join each daemon again.";

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z")]
    private static partial Regex NamePattern();
}
