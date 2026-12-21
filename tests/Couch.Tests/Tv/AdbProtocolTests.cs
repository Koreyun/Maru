using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Couch.Tv.Adb;

namespace Couch.Tests.Tv;

/// <summary>The built-in adb client against a fake TV. Nothing here touches the network.</summary>
public class AdbProtocolTests
{
    /// <summary>
    /// One 2048-bit key for all tests, because making keys is slow. Each use gets its own RSA
    /// object: RSA instances are not safe to share between tests running in parallel.
    /// </summary>
    private static readonly RSAParameters TestKeyParameters = MakeKey();
    internal static RSA TestKey => RSA.Create(TestKeyParameters);

    private static RSAParameters MakeKey()
    {
        using var k = RSA.Create(2048);
        return k.ExportParameters(true);
    }
    internal static string TestPublicKey => AdbPublicKey.FileText(TestKey.ExportParameters(false), "couch@test");

    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(5);

    private static Task<AdbConnectResult> Handshake(AdbConnection c, TimeSpan? authWait = null) =>
        c.HandshakeAsync(TestKey, TestPublicKey, Long, authWait ?? Long);

    // ---- header ----

    [Fact]
    public void Command_constants_spell_their_names_in_ascii()
    {
        foreach (var (cmd, name) in new[] { (AdbProtocol.Cnxn, "CNXN"), (AdbProtocol.Auth, "AUTH"), (AdbProtocol.Open, "OPEN"),
                     (AdbProtocol.Okay, "OKAY"), (AdbProtocol.Wrte, "WRTE"), (AdbProtocol.Clse, "CLSE"), (AdbProtocol.Stls, "STLS") })
        {
            var b = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, cmd);
            Assert.Equal(name, Encoding.ASCII.GetString(b));
        }
    }

    [Fact]
    public void Header_is_six_little_endian_fields_with_checksum_and_magic()
    {
        byte[] bytes = new AdbMessage(AdbProtocol.Cnxn, AdbProtocol.Version, AdbProtocol.MaxPayload, "host::\0").Encode();

        Assert.Equal(24 + 7, bytes.Length);
        Assert.Equal("CNXN", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(new byte[] { 0x01, 0x00, 0x00, 0x01 }, bytes[4..8]);         // version 0x01000001
        Assert.Equal(new byte[] { 0x00, 0x00, 0x04, 0x00 }, bytes[8..12]);        // 256 KiB
        Assert.Equal(new byte[] { 7, 0, 0, 0 }, bytes[12..16]);
        uint sum = (uint)"host::\0".Sum(ch => (int)ch);
        Assert.Equal(sum, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)));
        Assert.Equal(AdbProtocol.Cnxn ^ 0xFFFFFFFF, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20)));
        Assert.Equal("host::\0", Encoding.ASCII.GetString(bytes, 24, 7));

        var h = AdbHeader.Read(bytes);
        Assert.Equal(new AdbHeader(AdbProtocol.Cnxn, AdbProtocol.Version, AdbProtocol.MaxPayload, 7, sum, ~AdbProtocol.Cnxn), h);
    }

    [Fact]
    public void Checksum_is_the_plain_byte_sum_not_a_crc()
    {
        Assert.Equal(0u, AdbProtocol.Checksum([]));
        Assert.Equal(0x1FFu, AdbProtocol.Checksum([0xFF, 0xFF, 0x01]));
    }

    [Fact]
    public void A_header_whose_magic_does_not_match_is_rejected()
    {
        byte[] bytes = new AdbMessage(AdbProtocol.Okay, 1, 2, []).Encode();
        bytes[20] ^= 0x01;
        Assert.Throws<AdbProtocolException>(() => AdbHeader.Read(bytes));
    }

    // ---- handshake ----

    [Fact]
    public async Task Cnxn_handshake_without_auth_reads_the_devices_banner_and_limits()
    {
        var tv = new FakeAdbDevice { RequireAuth = false, MaxPayload = 4096 };
        using var c = new AdbConnection(tv);

        var r = await Handshake(c);

        Assert.True(r.Connected);
        var cnxn = Assert.Single(tv.Received);
        Assert.Equal((AdbProtocol.Cnxn, AdbProtocol.Version, AdbProtocol.MaxPayload, "host::\0"),
            (cnxn.Command, cnxn.Arg0, cnxn.Arg1, Encoding.UTF8.GetString(cnxn.Data)));
        Assert.Equal(FakeAdbDevice.Banner, c.Banner);
        Assert.Equal(AdbProtocol.Version, c.PeerVersion);
        Assert.Equal(4096u, c.PeerMaxPayload);
    }

    [Fact]
    public async Task A_tv_that_knows_the_key_accepts_the_signed_token_without_a_prompt()
    {
        var tv = new FakeAdbDevice { TrustedKeys = { TestKey } };
        using var c = new AdbConnection(tv);

        var r = await Handshake(c);

        Assert.Equal(AdbConnectState.Connected, r.State);
        Assert.Contains(tv.Received, m => m.Command == AdbProtocol.Auth && m.Arg0 == AdbProtocol.AuthSignature);
        Assert.Empty(tv.OfferedKeys);
    }

    [Fact]
    public async Task A_new_tv_is_offered_the_public_key_and_connects_once_allowed()
    {
        var tv = new FakeAdbDevice { Prompt = FakeAdbDevice.PromptAnswer.Allow };
        using var c = new AdbConnection(tv);

        var r = await Handshake(c);

        Assert.True(r.Connected);
        Assert.Equal([TestPublicKey + "\0"], tv.OfferedKeys);
        Assert.Equal(
            ["CNXN", "AUTH 2", "AUTH 3"],
            tv.Received.Select(m => AdbProtocol.Name(m.Command) + (m.Command == AdbProtocol.Auth ? " " + m.Arg0 : "")));
    }

    [Fact]
    public async Task A_tv_that_never_allows_this_pc_is_unauthorized_after_the_wait()
    {
        var tv = new FakeAdbDevice { Prompt = FakeAdbDevice.PromptAnswer.Ignore };
        using var c = new AdbConnection(tv);

        var r = await Handshake(c, authWait: Short);

        Assert.Equal(AdbConnectState.Unauthorized, r.State);
        Assert.Single(tv.OfferedKeys);
    }

    [Fact]
    public async Task A_tv_that_closes_after_the_prompt_is_unauthorized()
    {
        var tv = new FakeAdbDevice { Prompt = FakeAdbDevice.PromptAnswer.Close };
        using var c = new AdbConnection(tv);
        Assert.Equal(AdbConnectState.Unauthorized, (await Handshake(c)).State);
    }

    [Fact]
    public async Task A_tv_that_says_nothing_times_out()
    {
        var tv = new FakeAdbDevice { Silent = true };
        using var c = new AdbConnection(tv);

        var r = await c.HandshakeAsync(TestKey, TestPublicKey, Short, Long);

        Assert.Equal(AdbConnectState.Failed, r.State);
        Assert.Contains("did not answer", r.Detail);
    }

    [Fact]
    public async Task A_tv_that_wants_tls_says_so()
    {
        var tv = new FakeAdbDevice { AskForTls = true };
        using var c = new AdbConnection(tv);
        var r = await Handshake(c);
        Assert.Equal(AdbConnectState.Failed, r.State);
        Assert.Contains("adb.exe", r.Detail);
    }

    [Fact]
    public async Task Messages_split_into_single_bytes_are_put_back_together()
    {
        var tv = new FakeAdbDevice { TrustedKeys = { TestKey }, ReadChunk = 1, ShellOutput = _ => [Encoding.UTF8.GetBytes("ok\n")] };
        using var c = new AdbConnection(tv);
        Assert.True((await Handshake(c)).Connected);
        Assert.Equal("ok\n", (await c.ShellAsync("echo ok", Long)).Output);
    }

    [Fact]
    public async Task On_the_oldest_protocol_a_bad_data_checksum_is_an_error()
    {
        var tv = new FakeAdbDevice { RequireAuth = false, Version = AdbProtocol.VersionMin, HangShell = true };
        using var c = new AdbConnection(tv);
        Assert.True((await Handshake(c)).Connected);

        byte[] bad = new AdbMessage(AdbProtocol.Wrte, 1, 1, "x").Encode();
        bad[16] ^= 0x01;
        tv.SendRaw(bad);
        await Assert.ThrowsAsync<AdbProtocolException>(() => c.ReadAsync(Long, default));
    }

    // ---- shell ----

    [Fact]
    public async Task Shell_output_is_assembled_across_wrte_packets_and_each_is_acknowledged()
    {
        byte[] all = Encoding.UTF8.GetBytes("line one\nHDMI é 3\ndone");
        int split = Array.IndexOf(all, (byte)0xC3) + 1; // cut through the middle of the two-byte é
        var tv = new FakeAdbDevice
        {
            TrustedKeys = { TestKey },
            ShellOutput = _ => [all[..5], all[5..split], all[split..]],
        };
        using var c = new AdbConnection(tv);
        Assert.True((await Handshake(c)).Connected);

        var r = await c.ShellAsync("dumpsys tv_input", Long);

        Assert.True(r.Ok);
        Assert.Equal("line one\nHDMI é 3\ndone", r.Output);
        Assert.Equal(["dumpsys tv_input"], tv.ShellCommands);
        var open = tv.Received.Single(m => m.Command == AdbProtocol.Open);
        Assert.Equal("shell:dumpsys tv_input\0", Encoding.UTF8.GetString(open.Data));
        uint local = open.Arg0;
        var after = tv.Received.SkipWhile(m => m.Command != AdbProtocol.Open).Skip(1).ToList();
        Assert.Equal(3, after.Count(m => m.Command == AdbProtocol.Okay && m.Arg0 == local && m.Arg1 == 0x100));
        Assert.Equal(AdbProtocol.Clse, after[^1].Command);
        Assert.Equal((local, 0x100u), (after[^1].Arg0, after[^1].Arg1));
    }

    [Fact]
    public async Task A_shell_with_no_output_ends_at_clse()
    {
        var tv = new FakeAdbDevice { TrustedKeys = { TestKey } };
        using var c = new AdbConnection(tv);
        await Handshake(c);
        Assert.Equal(new AdbShellResult(true, ""), await c.ShellAsync("input keyevent 3", Long));
    }

    [Fact]
    public async Task A_shell_the_tv_refuses_to_open_fails()
    {
        var tv = new FakeAdbDevice { TrustedKeys = { TestKey }, ShellOutput = _ => null };
        using var c = new AdbConnection(tv);
        await Handshake(c);
        var r = await c.ShellAsync("input keyevent 3", Long);
        Assert.False(r.Ok);
        Assert.Contains("refused", r.Error);
    }

    [Fact]
    public async Task A_shell_that_never_finishes_times_out_with_what_it_printed()
    {
        var tv = new FakeAdbDevice { TrustedKeys = { TestKey }, HangShell = true, ShellOutput = _ => [Encoding.UTF8.GetBytes("partial")] };
        using var c = new AdbConnection(tv);
        await Handshake(c);

        var r = await c.ShellAsync("sleep 100", Short);

        Assert.False(r.Ok);
        Assert.Equal("partial", r.Output);
        Assert.Contains("did not finish", r.Error);
    }

    [Fact]
    public async Task Messages_for_other_streams_are_ignored()
    {
        var tv = new FakeAdbDevice { TrustedKeys = { TestKey }, HangShell = true };
        using var c = new AdbConnection(tv);
        await Handshake(c);
        var shell = c.ShellAsync("x", Long);
        tv.Send(new AdbMessage(AdbProtocol.Wrte, 0x100, 99, "not mine"));
        tv.Send(new AdbMessage(AdbProtocol.Clse, 0x100, 1, []));
        Assert.Equal(new AdbShellResult(true, ""), await shell);
    }

    // ---- signing and the public key ----

    [Fact]
    public void The_token_is_signed_as_a_sha1_digest_with_pkcs1_padding_like_adbd_checks()
    {
        byte[] token = RandomNumberGenerator.GetBytes(20);
        byte[] sig = AdbAuth.Sign(TestKey, token);

        using var pub = RSA.Create();
        pub.ImportParameters(TestKey.ExportParameters(false));
        Assert.True(AdbAuth.Verify(pub, token, sig));
        Assert.False(AdbAuth.Verify(pub, RandomNumberGenerator.GetBytes(20), sig));

        // Undo the signature by hand: s^e mod n must be 00 01 FF..FF 00, SHA-1's DigestInfo, then the raw token.
        var p = TestKey.ExportParameters(false);
        var n = new BigInteger(p.Modulus, isUnsigned: true, isBigEndian: true);
        var e = new BigInteger(p.Exponent, isUnsigned: true, isBigEndian: true);
        var m = BigInteger.ModPow(new BigInteger(sig, isUnsigned: true, isBigEndian: true), e, n);
        byte[] em = new byte[256];
        byte[] mb = m.ToByteArray(isUnsigned: true, isBigEndian: true);
        mb.CopyTo(em, 256 - mb.Length);
        byte[] digestInfo = Convert.FromHexString("3021300906052b0e03021a05000414");
        int padEnd = 256 - 20 - digestInfo.Length - 1;
        Assert.Equal(new byte[] { 0x00, 0x01 }, em[..2]);
        Assert.All(em[2..padEnd], b => Assert.Equal(0xFF, b));
        Assert.Equal(0x00, em[padEnd]);
        Assert.Equal(digestInfo, em[(padEnd + 1)..(256 - 20)]);
        Assert.Equal(token, em[^20..]);
    }

    [Fact]
    public void A_token_of_the_wrong_size_is_refused()
    {
        Assert.Throws<AdbProtocolException>(() => AdbAuth.Sign(TestKey, new byte[19]));
    }

    [Theory]
    [InlineData(1u, 0xFFFFFFFFu)]
    [InlineData(3u, 0x55555555u)]          // 3 * 0x55555555 = 0xFFFFFFFF
    [InlineData(0xFFFFFFFFu, 1u)]          // -1 * 1 = -1
    public void N0inv_is_minus_one_over_n0_mod_2_to_the_32(uint n0, uint expected)
    {
        Assert.Equal(expected, AdbPublicKey.N0Inv(n0));
        Assert.Equal(0xFFFFFFFFu, unchecked(n0 * expected));
    }

    [Fact]
    public void N0inv_holds_for_many_odd_numbers()
    {
        var rnd = new Random(1);
        for (int i = 0; i < 1000; i++)
        {
            uint n0 = (uint)rnd.NextInt64(0, uint.MaxValue) | 1;
            Assert.Equal(0xFFFFFFFFu, unchecked(n0 * AdbPublicKey.N0Inv(n0)));
        }
    }

    [Fact]
    public void Public_key_is_androids_mincrypt_struct_in_base64_then_the_name()
    {
        var p = TestKey.ExportParameters(false);
        string text = AdbPublicKey.FileText(p, "couch@test");

        Assert.EndsWith(" couch@test", text);
        byte[] s = Convert.FromBase64String(text[..text.IndexOf(' ')]);
        Assert.Equal(524, s.Length);
        uint Word(int i) => BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(i * 4));
        Assert.Equal(64u, Word(0));

        var n = new BigInteger(p.Modulus, isUnsigned: true, isBigEndian: true);
        var nWords = new BigInteger(s.AsSpan(8, 256), isUnsigned: true, isBigEndian: false);
        Assert.Equal(n, nWords);
        Assert.Equal((uint)(n & uint.MaxValue), Word(2));
        Assert.Equal(0xFFFFFFFFu, unchecked(Word(1) * Word(2)));                     // n0inv * n[0] = -1 mod 2^32
        var rr = new BigInteger(s.AsSpan(8 + 256, 256), isUnsigned: true, isBigEndian: false);
        Assert.Equal((BigInteger.One << 4096) % n, rr);                                 // R^2 mod n, R = 2^2048
        Assert.Equal(65537u, Word(2 + 64 + 64));
    }

    [Fact]
    public void Only_2048_bit_keys_are_accepted()
    {
        using var small = RSA.Create(1024);
        Assert.Throws<ArgumentException>(() => AdbPublicKey.Encode(small.ExportParameters(false)));
    }
}
