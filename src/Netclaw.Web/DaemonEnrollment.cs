// -----------------------------------------------------------------------
// <copyright file="DaemonEnrollment.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Netclaw.Actors.Protocol;

namespace Netclaw.Web;

internal sealed record EnrollmentCode(string Value, DateTimeOffset ExpiresAt);

internal enum EnrollmentStatus
{
    Joined,
    InvalidName,
    WrongCode,
    NameInUse,
    LockedOut
}

/// <summary>
/// Owns the open join code and the lockout. Both are process-local, so a restart ends an open code.
/// One code is open at a time: a new one replaces it.
/// </summary>
internal sealed class DaemonEnrollment(DaemonStore store, TimeProvider timeProvider)
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    // No 0, O, 1, or I, because a person can copy the code by hand.
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    private readonly Lock _lock = new();
    private readonly Dictionary<IPAddress, List<DateTimeOffset>> _failures = [];
    private EnrollmentCode? _open;

    public EnrollmentCode CreateCode()
    {
        var text = RandomNumberGenerator.GetString(Alphabet, 8);
        var code = new EnrollmentCode($"{text[..4]}-{text[4..]}", timeProvider.GetUtcNow() + Lifetime);
        lock (_lock)
            _open = code;
        return code;
    }

    public (EnrollmentStatus Status, string? Token) Join(WebLinkEnrollRequest request, IPAddress peer)
    {
        // One lock covers the check and the use, so two requests cannot use one code.
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            ForgetOldFailures(now);
            if (_failures.TryGetValue(peer, out var failures) && failures.Count >= MaxFailures)
                return (EnrollmentStatus.LockedOut, null);

            if (_open is not { } open || now >= open.ExpiresAt || !Matches(open.Value, request.Code))
            {
                if (failures is null)
                    _failures[peer] = failures = [];
                failures.Add(now);
                return (EnrollmentStatus.WrongCode, null);
            }

            // A bad name keeps the code open, so the operator can correct the name.
            if (!DaemonStore.IsValidName(request.Name))
                return (EnrollmentStatus.InvalidName, null);
            if (store.Add(request.Name, now) is not { } token)
                return (EnrollmentStatus.NameInUse, null);

            _open = null;
            return (EnrollmentStatus.Joined, token);
        }
    }

    private void ForgetOldFailures(DateTimeOffset now)
    {
        foreach (var (peer, times) in _failures.ToList())
        {
            times.RemoveAll(time => now - time >= Lifetime);
            if (times.Count == 0)
                _failures.Remove(peer);
        }
    }

    private static bool Matches(string expected, string? actual)
        => actual is not null
           && CryptographicOperations.FixedTimeEquals(
               Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual.Trim().ToUpperInvariant()));
}
