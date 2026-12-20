using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using Couch.Core.IO;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Tv.Adb;

/// <summary>
/// The public key in the form adbd reads (the adbkey.pub format): base64 of Android's
/// "mincrypt" RSAPublicKey struct, then " user@host". The struct is, in little-endian uint32s:
/// len (words in the modulus, 64 for 2048 bits), n0inv (-1/n[0] mod 2^32), n[len] (modulus,
/// least significant word first), rr[len] (R^2 mod n with R = 2^(32*len)), exponent.
/// </summary>
public static class AdbPublicKey
{
    /// <summary>adbd accepts 2048-bit keys only (ANDROID_PUBKEY_MODULUS_SIZE = 256 bytes).</summary>
    public const int ModulusBytes = 256;
    public const int Words = ModulusBytes / 4;
    public const int StructSize = 4 + 4 + ModulusBytes + ModulusBytes + 4;

    public static byte[] Encode(RSAParameters key)
    {
        if (key.Modulus is null || key.Exponent is null) throw new ArgumentException("RSA key without modulus or exponent");
        if (key.Modulus.Length != ModulusBytes) throw new ArgumentException($"adb needs a 2048-bit RSA key, this one is {key.Modulus.Length * 8} bits");
        var n = new BigInteger(key.Modulus, isUnsigned: true, isBigEndian: true);
        var bytes = new byte[StructSize];
        var b = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(b[0..], Words);
        uint n0 = BinaryPrimitives.ReadUInt32BigEndian(key.Modulus.AsSpan(ModulusBytes - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(b[4..], N0Inv(n0));
        WriteLittleEndian(n, b.Slice(8, ModulusBytes));
        WriteLittleEndian(RR(n), b.Slice(8 + ModulusBytes, ModulusBytes));
        BinaryPrimitives.WriteUInt32LittleEndian(b[(8 + 2 * ModulusBytes)..], Exponent(key.Exponent));
        return bytes;
    }

    /// <summary>The adbkey.pub line: base64 struct, a space, then a name shown in adb_keys.</summary>
    public static string FileText(RSAParameters key, string userAtHost) =>
        Convert.ToBase64String(Encode(key)) + " " + userAtHost;

    /// <summary>-1 / n0 mod 2^32 (n0 is odd because n is). Newton's iteration doubles the correct bits each step.</summary>
    public static uint N0Inv(uint n0)
    {
        if ((n0 & 1) == 0) throw new ArgumentException("modulus must be odd");
        uint x = n0; // correct to 3 bits for any odd n0
        for (int i = 0; i < 5; i++) x = unchecked(x * (2 - n0 * x));
        return unchecked(0u - x);
    }

    /// <summary>R^2 mod n, with R = 2^2048.</summary>
    public static BigInteger RR(BigInteger n) => BigInteger.ModPow(2, 2 * 8 * ModulusBytes, n);

    private static uint Exponent(byte[] e)
    {
        if (e.Length > 4) throw new ArgumentException("RSA exponent too large for adb");
        uint v = 0;
        foreach (byte x in e) v = (v << 8) | x;
        return v;
    }

    private static void WriteLittleEndian(BigInteger v, Span<byte> into)
    {
        into.Clear();
        byte[] le = v.ToByteArray(isUnsigned: true, isBigEndian: false);
        if (le.Length > into.Length) throw new ArgumentException("number does not fit");
        le.CopyTo(into);
    }
}

/// <summary>Answers the device's AUTH TOKEN the way adbd checks it.</summary>
public static class AdbAuth
{
    public const int TokenSize = 20;

    /// <summary>
    /// adbd verifies with RSA_verify(NID_sha1, token, 20, signature, key): the 20-byte token is
    /// treated as an already-computed SHA-1 digest, wrapped in the SHA-1 DigestInfo and signed
    /// with PKCS#1 v1.5. SignHash does exactly that; the token is not hashed again.
    /// </summary>
    public static byte[] Sign(RSA key, byte[] token)
    {
        if (token.Length != TokenSize) throw new AdbProtocolException($"adb AUTH token is {token.Length} bytes, expected {TokenSize}");
        return key.SignHash(token, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
    }

    /// <summary>What adbd does with the signature; used by tests and the fake device.</summary>
    public static bool Verify(RSA publicKey, byte[] token, byte[] signature) =>
        token.Length == TokenSize && publicKey.VerifyHash(token, signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
}

/// <summary>
/// The RSA key the built-in client signs in with. By default Couch's own pair in
/// %LOCALAPPDATA%\Maru\adbkey (+ .pub), made on first use in adb's own file formats
/// (PKCS#8 PEM private key, adbkey.pub public key). A read-only store uses an existing key
/// (the Android SDK's ~/.android/adbkey) and never writes next to it. The private key is
/// never logged or printed.
/// </summary>
public sealed class AdbKeyStore(IFileSystem files, string privateKeyPath, bool readOnly, string userAtHost, ILogger log)
{
    private readonly object _gate = new();
    private RSA? _key;
    private string? _publicText;

    public string PrivateKeyPath => privateKeyPath;
    public string PublicKeyPath => privateKeyPath + ".pub";
    public bool ReadOnly => readOnly;

    /// <summary>
    /// Couch's key, or the SDK's when useSdkKey is on and that key exists. Missing SDK key:
    /// Couch's own is used instead, and that is logged.
    /// </summary>
    public static AdbKeyStore Choose(IFileSystem files, bool useSdkKey, string couchKeyPath, string sdkKeyPath, string userAtHost, ILogger log)
    {
        if (useSdkKey)
        {
            if (files.FileExists(sdkKeyPath)) return new AdbKeyStore(files, sdkKeyPath, readOnly: true, userAtHost, log);
            log.Line($"tv: TvAdbUseSdkKey is on but {sdkKeyPath} does not exist; using Maru's own key");
        }
        return new AdbKeyStore(files, couchKeyPath, readOnly: false, userAtHost, log);
    }

    /// <summary>Loads the key, making a new 2048-bit pair first if this store may and there is none.</summary>
    public RSA Key()
    {
        lock (_gate)
        {
            if (_key is not null) return _key;
            var rsa = RSA.Create();
            if (files.FileExists(privateKeyPath))
            {
                rsa.ImportFromPem(files.ReadAllText(privateKeyPath));
                if (rsa.KeySize != 2048) throw new CryptographicException($"{privateKeyPath} is a {rsa.KeySize}-bit key; adb needs 2048 bits");
                if (!readOnly && !files.FileExists(PublicKeyPath)) WritePublic(rsa);
                log.Line($"tv: adb key loaded from {privateKeyPath}");
            }
            else
            {
                if (readOnly) throw new FileNotFoundException("adb key not found", privateKeyPath);
                rsa.Dispose();
                rsa = RSA.Create(2048); // made here, under the lock, not lazily on first use elsewhere
                string? dir = Path.GetDirectoryName(privateKeyPath);
                if (!string.IsNullOrEmpty(dir)) files.CreateDirectory(dir);
                files.WriteAllText(privateKeyPath, rsa.ExportPkcs8PrivateKeyPem() + "\n");
                WritePublic(rsa);
                log.Line($"tv: new adb key made at {privateKeyPath} (the TV will ask once to allow this PC)");
            }
            return _key = rsa;
        }
    }

    /// <summary>The payload of AUTH RSAPUBLICKEY (without the trailing NUL).</summary>
    public string PublicKeyText()
    {
        var key = Key();
        lock (_gate) return _publicText ??= AdbPublicKey.FileText(key.ExportParameters(false), userAtHost);
    }

    private void WritePublic(RSA rsa) =>
        files.WriteAllText(PublicKeyPath, AdbPublicKey.FileText(rsa.ExportParameters(false), userAtHost) + "\n");
}
