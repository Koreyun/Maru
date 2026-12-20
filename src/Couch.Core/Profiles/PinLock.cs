using System.Security.Cryptography;
using Couch.Core.Secrets;

namespace Couch.Core.Profiles;

/// <summary>What a PIN attempt got.</summary>
public enum PinOutcome
{
    Right,
    Wrong,
    /// <summary>Too many wrong tries: no PIN is checked until <see cref="PinAnswer.LockedUntilUtc"/>.</summary>
    Locked,
    /// <summary>No PIN is set: a Kids profile cannot be left from the couch (set one in the desk window).</summary>
    NoPin,
}

public sealed record PinAnswer(PinOutcome Outcome, int TriesLeft, DateTime? LockedUntilUtc)
{
    public bool Ok => Outcome == PinOutcome.Right;

    /// <summary>What the PIN pad says under the dots.</summary>
    public string Words(DateTime nowUtc) => Outcome switch
    {
        PinOutcome.Right => "",
        PinOutcome.NoPin => "No PIN is set. Set one in Maru's settings on the desk.",
        PinOutcome.Locked when LockedUntilUtc is { } until => $"Too many tries. Try again in {Math.Max(1, (int)Math.Ceiling((until - nowUtc).TotalSeconds))} s.",
        _ => TriesLeft == 1 ? "That is not the PIN. One more try." : $"That is not the PIN. {TriesLeft} more tries.",
    };
}

/// <summary>
/// The PIN that guards leaving a Kids profile. Exactly four
/// digits, set in the desk window. Only a salted PBKDF2 hash is kept, and that is sealed for this
/// Windows user with DPAPI (ISecretProtector) before it goes into profiles.json. Tries are
/// rate-limited: after <see cref="TriesBeforeLock"/> wrong ones in a row the pad locks for
/// <see cref="FirstLock"/>, each wrong try after that doubles it (up to <see cref="LongestLock"/>),
/// and the right PIN clears it all.
/// </summary>
public sealed class PinLock(ISecretProtector protector, Func<DateTime> utcNow)
{
    public const int Length = 4;
    public const int TriesBeforeLock = 3;
    public static readonly TimeSpan FirstLock = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan LongestLock = TimeSpan.FromMinutes(15);
    private const int Iterations = 100_000, SaltBytes = 16, HashBytes = 32;

    private int _wrong;
    private TimeSpan _lock = TimeSpan.Zero;
    private DateTime? _lockedUntil;

    /// <summary>Exactly four digits (0 to 9).</summary>
    public static bool IsValid(string? pin) => pin is { Length: Length } && pin.All(c => c is >= '0' and <= '9');

    /// <summary>The PIN sealed for profiles.json: DPAPI over the salt and the PBKDF2 hash, as base64.</summary>
    public string Seal(string pin)
    {
        if (!IsValid(pin)) throw new ArgumentException("a PIN is four digits", nameof(pin));
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Hash(pin, salt);
        return Convert.ToBase64String(protector.Protect([.. salt, .. hash]));
    }

    /// <summary>The pad is locked now (too many wrong tries).</summary>
    public bool Locked(out DateTime until)
    {
        until = _lockedUntil ?? default;
        return _lockedUntil is { } u && utcNow() < u;
    }

    /// <summary>Checks a PIN against the sealed one, counting wrong tries.</summary>
    public PinAnswer Try(string pin, string sealedPin)
    {
        if (sealedPin.Length == 0) return new(PinOutcome.NoPin, 0, null);
        if (Locked(out var until)) return new(PinOutcome.Locked, 0, until);
        if (Matches(pin, sealedPin))
        {
            _wrong = 0;
            _lock = TimeSpan.Zero;
            _lockedUntil = null;
            return new(PinOutcome.Right, TriesBeforeLock, null);
        }
        _wrong++;
        if (_wrong >= TriesBeforeLock)
        {
            _lock = _lock == TimeSpan.Zero ? FirstLock : TimeSpan.FromTicks(Math.Min(_lock.Ticks * 2, LongestLock.Ticks));
            _lockedUntil = utcNow() + _lock;
            return new(PinOutcome.Locked, 0, _lockedUntil);
        }
        return new(PinOutcome.Wrong, TriesBeforeLock - _wrong, null);
    }

    private bool Matches(string pin, string sealedPin)
    {
        if (!IsValid(pin)) return false;
        byte[] plain;
        try { plain = protector.Unprotect(Convert.FromBase64String(sealedPin)); }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
        if (plain.Length != SaltBytes + HashBytes) return false;
        return CryptographicOperations.FixedTimeEquals(Hash(pin, plain[..SaltBytes]), plain[SaltBytes..]);
    }

    private static byte[] Hash(string pin, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(pin, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
}
