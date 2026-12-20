using System.Security.Cryptography;

namespace Couch.Core.Remote;

/// <summary>A pairing code on the TV and when it stops working.</summary>
public sealed record PairingCode(string Code, DateTime ExpiresUtc);

/// <summary>Why a pairing attempt did not pair.</summary>
public enum PairingRefusal
{
    /// <summary>It paired.</summary>
    None,

    /// <summary>No code is on the TV (none was asked for, it was used, or too many wrong tries burnt it).</summary>
    NoCode,

    /// <summary>The code on the TV has run out; Pair a phone shows a new one.</summary>
    Expired,

    /// <summary>The digits were wrong.</summary>
    Wrong,

    /// <summary>This address has tried too often; it waits until the window has passed.</summary>
    TooManyTries,
}

/// <summary>The answer to a pairing attempt: the new token on success (given to the phone once, never kept).</summary>
public sealed record PairingResult(PairingRefusal Refusal, string? Token = null, PairedPhone? Phone = null)
{
    public bool Paired => Refusal == PairingRefusal.None;
}

/// <summary>
/// Pairing a phone with the remote. The TV shows a one-time
/// six-digit code (Pair a phone in Settings); the phone sends it once and gets a long random
/// token back, which its browser keeps in a cookie. From then on only the token counts.
///
/// Guessing is bounded three ways: a code lasts <see cref="CodeLifetime"/>, it is burnt after
/// <see cref="MaxWrongPerCode"/> wrong tries from anywhere (the TV must show a new one), and one
/// address may try at most <see cref="MaxTriesPerAddress"/> times in <see cref="TryWindow"/>.
/// With a million codes and ten tries the chance of a guess is one in a hundred thousand per
/// code shown. Codes are compared in constant time. Thread-safe: the server calls it from its
/// request threads and the shell's Pair a phone from the pipe.
/// </summary>
public sealed class RemotePairing(PairedPhones phones, Func<DateTime>? utcNow = null, Func<int, int>? randomBelow = null)
{
    /// <summary>How long a code on the TV works.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    /// <summary>Wrong tries (from any address) before the code on the TV is burnt.</summary>
    public const int MaxWrongPerCode = 10;

    /// <summary>Tries one address may make in <see cref="TryWindow"/>, right or wrong.</summary>
    public const int MaxTriesPerAddress = 5;

    public static readonly TimeSpan TryWindow = TimeSpan.FromMinutes(5);

    public const int CodeDigits = 6;

    private readonly Func<DateTime> _now = utcNow ?? (() => DateTime.UtcNow);
    private readonly Func<int, int> _random = randomBelow ?? RandomNumberGenerator.GetInt32;
    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<DateTime>> _tries = new(StringComparer.Ordinal);
    private PairingCode? _code;
    private int _wrong;

    /// <summary>The code on the TV now, or null (none asked for, used, burnt or run out).</summary>
    public PairingCode? Current
    {
        get
        {
            lock (_gate) return _code is { } c && _now() < c.ExpiresUtc ? c : null;
        }
    }

    /// <summary>A new code for the TV; any earlier one stops working.</summary>
    public PairingCode NewCode()
    {
        lock (_gate)
        {
            string digits = string.Concat(Enumerable.Range(0, CodeDigits).Select(_ => (char)('0' + _random(10))));
            _code = new PairingCode(digits, _now() + CodeLifetime);
            _wrong = 0;
            return _code;
        }
    }

    /// <summary>The pairing screen closed: its code stops working at once.</summary>
    public void Cancel()
    {
        lock (_gate) _code = null;
    }

    /// <summary>
    /// A phone at <paramref name="address"/> sent <paramref name="attempt"/>. On success the code
    /// is used up and a phone named <paramref name="phoneName"/> is added to the paired list.
    /// </summary>
    public PairingResult TryPair(string? attempt, string address, string phoneName)
    {
        lock (_gate)
        {
            var now = _now();
            if (!TakeTry(address, now)) return new(PairingRefusal.TooManyTries);
            if (_code is not { } code) return new(PairingRefusal.NoCode);
            if (now >= code.ExpiresUtc)
            {
                _code = null;
                return new(PairingRefusal.Expired);
            }
            string tried = (attempt ?? "").Trim();
            bool right = tried.Length == CodeDigits && CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(tried), System.Text.Encoding.ASCII.GetBytes(code.Code));
            if (!right)
            {
                if (++_wrong >= MaxWrongPerCode) _code = null;
                return new(PairingRefusal.Wrong);
            }
            var (token, phone) = phones.Add(phoneName, now); // first: if it cannot be saved, the code still works
            _code = null;
            return new(PairingRefusal.None, token, phone);
        }
    }

    /// <summary>Counts a try from an address; false when it has used up its window.</summary>
    private bool TakeTry(string address, DateTime now)
    {
        if (!_tries.TryGetValue(address, out var times)) _tries[address] = times = new Queue<DateTime>();
        while (times.Count > 0 && now - times.Peek() >= TryWindow) times.Dequeue();
        if (times.Count >= MaxTriesPerAddress) return false;
        times.Enqueue(now);
        // Old addresses are forgotten, so the table never grows without end.
        if (_tries.Count > 256)
            foreach (var key in _tries.Where(kv => kv.Value.Count == 0 || now - kv.Value.Last() >= TryWindow).Select(kv => kv.Key).ToList())
                _tries.Remove(key);
        return true;
    }
}
