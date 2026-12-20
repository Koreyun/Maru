using System.Diagnostics;
using System.Runtime.InteropServices;
using Couch.Core.Audio.Surround;
using Couch.Core.Input;
using Couch.Core.Logging;
using Couch.Platform.Windows.Audio.Surround;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Serilog;

namespace Couch.Agent;

/// <summary>
/// maru-agent surround ...: the multi-device surround proof of concept.
/// Nothing here changes a default device or Windows' speaker setup; only "run" and "tone" make
/// sound, and only with --live.
/// </summary>
internal static class SurroundCommand
{
    /// <summary>Endpoints whose sound goes nowhere audible: the self test's outputs.</summary>
    private static readonly string[] SilentNames = ["Steam Streaming", "CABLE Input"];

    private static readonly string[] FlagsWithoutValue = ["--live", "--dolby", "--router", "--pad"];

    private static string Ffmpeg() => DolbyDigitalEncoder.Find(Environment.GetEnvironmentVariable("MARU_FFMPEG"))
        ?? throw new InvalidOperationException("--dolby needs ffmpeg.exe (on PATH, from winget's Gyan.FFmpeg, or MARU_FFMPEG)");

    public static int Run(string[] args, bool live, ILogger log)
    {
        var wordList = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) { wordList.Add(args[i].ToLowerInvariant()); continue; }
            if (!FlagsWithoutValue.Contains(args[i], StringComparer.OrdinalIgnoreCase)) i++; // its value
        }
        var words = wordList.ToArray();
        string? Opt(string name)
        {
            int i = Array.FindIndex(args, a => string.Equals(a, "--" + name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        switch (words)
        {
            case ["devices"]: return Devices();
            case ["selftest"]: return SelfTest(log, Opt("outputs"));
            case ["tone", var device]: return Tone(device, live, int.TryParse(Opt("seconds"), out int s) ? s : 10, log);
            case ["run"]: return RunRouter(live, Opt, log, args.Any(a => string.Equals(a, "--dolby", StringComparison.OrdinalIgnoreCase)), args);
            case ["measure"] when args.Any(a => string.Equals(a, "--router", StringComparison.OrdinalIgnoreCase)) || Opt("front") is not null:
                return MeasureRouter(live, Opt, args.Any(a => string.Equals(a, "--dolby", StringComparison.OrdinalIgnoreCase)), log);
            case ["measure"]: return Measure(live, Opt, log);
            default:
                Console.WriteLine("""
                    surround devices           playback devices: format, ID, which could be the virtual 5.1 device
                    surround selftest          silent check of the router on virtual devices (no speakers, no TV):
                                               every 5.1 channel lands only on its output, and the delays hold
                                               [--outputs "front;left;right"]  name parts of silent devices to use
                    surround tone <device> --live [--seconds 10]
                                               a quiet tone on one device (is a Bluetooth speaker taking continuous sound?)
                    surround measure --live [--devices "Game Room speaker;Realtek"] [--mic <name>] [--repeats 5]
                                               sweeps through each device in turn, heard by the microphone: how late
                                               each speaker really is (against Windows' audio engine), and the delays
                                               that line them up
                    surround measure --live --front <name> --right <name> [--dolby]
                                               through the router: sweeps on the centre (front) and the right
                                               surround in turn; how much later the front is than the right.
                                               --dolby sends the front as Dolby Digital 5.1 (a real centre on a
                                               soundbar behind the TV)
                    surround run --live --front <name> [--left <name>] [--right <name>]
                                 [--virtual <name>] [--source virtual|channels|clicks|centre]
                                 [--delays f,l,r] [--centre 0.707] [--lfe 0.5] [--seconds N] [--dolby] [--pad] [--save <file>]
                                               the router itself. --source channels plays each channel in turn
                                               (FL, C, FR, SR, SL, LFE); clicks plays a click on every speaker at
                                               once, to line them up by ear. Keys while running: f l r pick an
                                               output, [ ] -/+ 1 ms, { } -/+ 10 ms, m mute it, s swap surrounds, q stop.
                           --pad: the same from a controller (D-pad picks and nudges 1 ms,
                           LB/RB 10 ms, B done); --save writes the final delays to a file.
                    """);
                return 2;
        }
    }

    private static List<MMDevice> Active()
    {
        var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
    }

    private static MMDevice Find(List<MMDevice> all, string part) =>
        all.FirstOrDefault(d => string.Equals(d.ID, part, StringComparison.OrdinalIgnoreCase))
        ?? all.FirstOrDefault(d => d.FriendlyName.Contains(part, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"no playback device matching '{part}'; there are: {string.Join(", ", all.Select(d => d.FriendlyName))}");

    private static (int Ch, int Rate, uint Mask) Format(MMDevice d)
    {
        using var c = d.CreateAudioClient();
        var f = c.MixFormat;
        return (f.Channels, f.SampleRate, f is WaveFormatExtensible x ? (uint)Convert.ToInt64((object)x.ChannelMask) : 0);
    }

    private static int Devices()
    {
        foreach (var d in Active())
        {
            try
            {
                var (ch, rate, mask) = Format(d);
                string what = SurroundLayout.From(ch, mask).Describe();
                string note = d.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase)
                    ? ch >= 6 ? "  <- virtual device, ready for 5.1" : "  <- virtual device; set it to 5.1 in the Sound panel (Configure) to carry surround"
                    : "";
                Console.WriteLine($"{d.FriendlyName}\n    {what}, {rate} Hz{note}\n    {d.ID}");
            }
            catch (Exception ex) { Console.WriteLine($"{d.FriendlyName}\n    could not read its format: {ex.Message}\n    {d.ID}"); }
        }
        return 0;
    }

    // ---- Sources -------------------------------------------------------------------------------

    /// <summary>A 5.1 (side) source of six steady tones, one frequency per channel, all at once.</summary>
    private sealed class ToneSource(int rate, double[] hz, double level) : ISurroundSource
    {
        private long _n;
        public int Channels => 6;
        public int SampleRate => rate;
        public uint ChannelMask => SurroundLayout.FivePointOneSide;
        public void Fill(Span<float> buf, int frames)
        {
            for (int f = 0; f < frames; f++, _n++)
                for (int c = 0; c < 6; c++)
                    buf[f * 6 + c] = hz[c] <= 0 ? 0 : (float)(level * Math.Sin(2 * Math.PI * hz[c] * _n / rate));
        }
    }

    /// <summary>Short clicks on every channel at once, every <paramref name="everyMs"/> ms (or on the channels in <paramref name="only"/>).</summary>
    private sealed class ClickSource(int rate, int everyMs, double level) : ISurroundSource
    {
        private long _n;
        public int Channels => 6;
        public int SampleRate => rate;
        public uint ChannelMask => SurroundLayout.FivePointOneSide;
        public void Fill(Span<float> buf, int frames)
        {
            long period = (long)rate * everyMs / 1000, len = rate / 500; // 2 ms
            for (int f = 0; f < frames; f++, _n++)
            {
                long p = _n % period;
                float v = p < len ? (float)(level * Math.Sin(Math.PI * p / len) * Math.Sin(2 * Math.PI * 2000 * p / rate)) : 0;
                for (int c = 0; c < 6; c++) buf[f * 6 + c] = c == 3 ? 0 : v; // not the LFE: a 2 kHz click is not bass
            }
        }
    }

    /// <summary>
    /// A recording (raw 48 kHz mono float) looped on every speaker at once, for lining them up by ear:
    /// dialogue out of step sounds like an echo.
    /// </summary>
    private sealed class FileSource(float[] mono, double level) : ISurroundSource
    {
        private long _n;
        public int Channels => 6;
        public int SampleRate => 48000;
        public uint ChannelMask => SurroundLayout.FivePointOneSide;
        public void Fill(Span<float> buf, int frames)
        {
            for (int f = 0; f < frames; f++, _n++)
            {
                float v = (float)(level * mono[_n % mono.Length]);
                for (int c = 0; c < 6; c++) buf[f * 6 + c] = c is 2 or 3 ? 0 : v; // front pair, not the centre: the soundbar's left and right sit nearer the surrounds' height
            }
        }

        public static FileSource Load(string path, double level)
        {
            var bytes = File.ReadAllBytes(path);
            var mono = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, mono, 0, mono.Length * 4);
            return new FileSource(mono, level);
        }
    }

    /// <summary>Windows' speaker test order: a second of beeps on FL, C, FR, SR, SL, then a low hum on LFE.</summary>
    private sealed class ChannelWalkSource(int rate, double level, Action<string> say) : ISurroundSource
    {
        private static readonly (int Ch, string Name)[] Order = [(0, "front left"), (2, "centre"), (1, "front right"), (5, "surround right"), (4, "surround left"), (3, "LFE")];
        private long _n;
        private int _last = -1;
        private readonly Random _r = new(1);
        public int Channels => 6;
        public int SampleRate => rate;
        public uint ChannelMask => SurroundLayout.FivePointOneSide;
        public void Fill(Span<float> buf, int frames)
        {
            buf[..(frames * 6)].Clear();
            for (int f = 0; f < frames; f++, _n++)
            {
                long step = _n / (rate * 3 / 2); // 1.5 s per channel: 1 s sound, 0.5 s gap
                int idx = (int)(step % Order.Length);
                if (idx != _last) { _last = idx; say("now: " + Order[idx].Name); }
                if (_n % (rate * 3 / 2) >= rate) continue;
                var (ch, _) = Order[idx];
                // Beeps, not noise: noise through a soundbar sounds like static. Four 150 ms
                // beeps at 660 Hz say where a speaker is; the LFE gets a steady 50 Hz hum.
                double inSlot = (_n % (rate * 3 / 2)) / (double)rate;
                bool beep = inSlot % 0.25 < 0.15;
                buf[f * 6 + ch] = ch == 3
                    ? (float)(level * Math.Sin(2 * Math.PI * 50 * _n / rate))
                    : beep ? (float)(level * Math.Sin(2 * Math.PI * 660 * _n / rate)) : 0;
            }
        }
    }

    // ---- tone ----------------------------------------------------------------------------------

    private static int Tone(string device, bool live, int seconds, ILogger log)
    {
        var dev = Find(Active(), device);
        if (!live)
        {
            Console.WriteLine($"would play a quiet 440 Hz tone on {dev.FriendlyName} for {seconds} s (add --live)");
            return 0;
        }
        var (ch, rate, _) = Format(dev);
        log.Line($"surround tone: {dev.FriendlyName} ({ch} ch {rate} Hz), {seconds} s");
        var sig = new NAudio.Wave.SampleProviders.SignalGenerator(rate, ch) { Frequency = 440, Gain = 0.1 };
        using var o = new WasapiOut(dev, AudioClientShareMode.Shared, true, 50);
        o.Init(sig);
        var sw = Stopwatch.StartNew();
        o.Play();
        while (sw.Elapsed.TotalSeconds < seconds && o.PlaybackState == PlaybackState.Playing) Thread.Sleep(100);
        bool ok = o.PlaybackState == PlaybackState.Playing;
        o.Stop();
        Console.WriteLine(ok ? $"played {seconds} s without the device stopping" : $"the device stopped after {sw.Elapsed.TotalSeconds:0.0} s");
        return ok ? 0 : 1;
    }

    // ---- run -----------------------------------------------------------------------------------

    private static int RunRouter(bool live, Func<string, string?> opt, ILogger log, bool dolby = false, string[]? args = null)
    {
        var all = Active();
        var front = Find(all, opt("front") ?? throw new InvalidOperationException("--front <device> is needed"));
        var left = opt("left") is { } l ? Find(all, l) : null;
        var right = opt("right") is { } r ? Find(all, r) : null;
        string source = opt("source") ?? "virtual";
        if (!source.StartsWith("file:")) source = source.ToLowerInvariant();
        var virt = source == "virtual" ? Find(all, opt("virtual") ?? "CABLE Input") : null;
        int[] delays = (opt("delays") ?? "0,0,0").Split(',').Select(s => int.Parse(s.Trim())).Concat([0, 0, 0]).Take(3).ToArray();
        var mix = new SurroundMix
        {
            CentreGain = double.TryParse(opt("centre"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double cg) ? cg : 0.707,
            LfeGain = double.TryParse(opt("lfe"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lg) ? lg : 0.5,
        };
        int seconds = int.TryParse(opt("seconds"), out int s) ? s : 0;

        string plan = $"front {front.FriendlyName} (+{delays[0]} ms), left {left?.FriendlyName ?? "none"} (+{delays[1]} ms), " +
                      $"right {right?.FriendlyName ?? "none"} (+{delays[2]} ms), source {(virt?.FriendlyName ?? source)}";
        if (!live)
        {
            Console.WriteLine("would route: " + plan + "\n(add --live to play; nothing changes the default device)");
            return 0;
        }

        ISurroundSource? src = source switch
        {
            "virtual" => null,
            "clicks" => new ClickSource(48000, 1000, 0.5),
            "channels" => new ChannelWalkSource(48000, 0.25, t => Console.WriteLine("  " + t)),
            "centre" => new ToneSource(48000, [0, 0, 440, 0, 0, 0], 0.2),
            _ when source.StartsWith("file:") => FileSource.Load(source[5..], double.TryParse(opt("level"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double fl) ? fl : 0.25),
            _ => throw new InvalidOperationException("--source is virtual, channels or clicks"),
        };
        using var router = new SurroundRouter(new SurroundRouterOptions
        {
            VirtualId = virt?.ID ?? "",
            FrontId = front.ID, LeftId = left?.ID ?? "", RightId = right?.ID ?? "",
            FrontDelayMs = delays[0], LeftDelayMs = delays[1], RightDelayMs = delays[2],
            Mix = mix, Source = src,
            Overlay = virt is not null && opt("overlay") is { } ovf && ovf.StartsWith("file:")
                ? FileSource.Load(ovf[5..], double.TryParse(opt("level"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ol) ? ol : 0.25)
                : null,
            FrontDolbyDigitalFfmpeg = dolby ? Ffmpeg() : "",
        }, log);
        router.OutputLost += (o, why) => Console.WriteLine($"  ! lost {o}: {why} (folded into the front; trying again)");
        router.Start();
        router.OverlayOn = pad_wanted(args) && opt("overlay") is not null;
        Console.WriteLine("routing: " + plan);

        var sel = SurroundOutput.Front;
        var sw = Stopwatch.StartNew();
        var lastPrint = TimeSpan.Zero;
        // --pad: line the speakers up from the couch with a controller.
        // Only the D-pad, the bumpers and B, so a press that also reaches Maru's own screen does nothing there.
        var pad = args?.Any(a => string.Equals(a, "--pad", StringComparison.OrdinalIgnoreCase)) == true ? new Couch.Platform.Windows.Input.XInputGamepad() : null;
        string? saveTo = opt("save");
        var held = GamepadButtons.None;
        var outs = new[] { SurroundOutput.Front, SurroundOutput.Left, SurroundOutput.Right }
            .Where(o => o == SurroundOutput.Front || (o == SurroundOutput.Left ? left : right) is not null).ToArray();
        void Show()
        {
            if (pad is null) return;
            try { Console.Clear(); } catch (IOException) { }
            Console.WriteLine("\n   SPEAKER SYNC\n");
            Console.WriteLine("   D-pad left/right: pick a speaker     D-pad up/down: 1 ms     LB/RB: 10 ms     Y: mute/unmute     B: done\n");
            foreach (var o in outs)
            {
                string name = o switch { SurroundOutput.Front => "Soundbar", SurroundOutput.Left => "Left surround", _ => "Right surround" };
                Console.WriteLine($"   {(o == sel ? ">>" : "  ")} {name,-16} {delays[(int)o],5} ms later{(mix.Trim(o).Muted ? "   (muted)" : "")}");
            }
            Console.WriteLine("\n   Turn a speaker later until they sound like one. Later, press both sticks in together to come back here.");
        }
        void ToggleMute(SurroundOutput o)
        {
            var t = mix.Trim(o) with { Muted = !mix.Trim(o).Muted };
            mix = o switch { SurroundOutput.Left => mix with { Left = t }, SurroundOutput.Right => mix with { Right = t }, _ => mix with { Front = t } };
            router.SetMix(mix);
        }
        // --mute left|right|front: start with one muted, to line up two speakers before the third.
        if (opt("mute") is { } mu && Enum.TryParse<SurroundOutput>(mu, true, out var mo)) ToggleMute(mo);
        if (pad is not null)
        {
            // Over Maru's full-screen window, so it can be seen from the couch.
            nint con = GetConsoleWindow();
            if (con != 0) { ShowWindow(con, 3); SetWindowPos(con, -1, 0, 0, 0, 0, 0x0003); SetForegroundWindow(con); }
        }
        Show();
        bool done = false;
        bool syncing = pad is not null;
        while (!done && (seconds == 0 || sw.Elapsed.TotalSeconds < seconds))
        {
            if (pad is not null && !syncing)
            {
                // Back to the sync screen mid-film: both sticks pressed in together (Maru does nothing with that),
                // for a speaker whose own buffer moved while playing.
                var st0 = pad.Read();
                var now0 = st0.Connected ? st0.Buttons : GamepadButtons.None;
                var both = GamepadButtons.LeftThumb | GamepadButtons.RightThumb;
                if ((now0 & both) == both && (held & both) != both)
                {
                    syncing = true;
                    router.OverlayOn = opt("overlay") is not null;
                    log.Line("surround sync: reopened");
                    nint con = GetConsoleWindow();
                    if (con != 0) { ShowWindow(con, 3); SetWindowPos(con, -1, 0, 0, 0, 0, 0x0003); SetForegroundWindow(con); }
                    Show();
                }
                held = now0;
            }
            else if (pad is not null)
            {
                var st = pad.Read();
                var now = st.Connected ? st.Buttons : GamepadButtons.None;
                var pressed = now & ~held;
                held = now;
                int idx = Array.IndexOf(outs, sel);
                int step = 0;
                if ((pressed & GamepadButtons.DPadRight) != 0) sel = outs[(idx + 1) % outs.Length];
                if ((pressed & GamepadButtons.DPadLeft) != 0) sel = outs[(idx + outs.Length - 1) % outs.Length];
                if ((pressed & GamepadButtons.DPadUp) != 0) step = 1;
                if ((pressed & GamepadButtons.DPadDown) != 0) step = -1;
                if ((pressed & GamepadButtons.RightShoulder) != 0) step = 10;
                if ((pressed & GamepadButtons.LeftShoulder) != 0) step = -10;
                if ((pressed & GamepadButtons.B) != 0)
                {
                    if (router.OverlayOn)
                    {
                        // Synced: the film plays on this same run, the screen steps aside, and the controller is Maru's again.
                        router.OverlayOn = false;
                        string now2 = string.Join(",", delays);
                        log.Line($"surround sync: done, delays {now2}; playing the virtual device now");
                        if (saveTo is not null) File.WriteAllText(saveTo, now2);
                        nint con = GetConsoleWindow();
                        if (con != 0) { SetWindowPos(con, -2, 0, 0, 0, 0, 0x0003); ShowWindow(con, 6); }
                        syncing = false;
                        continue;
                    }
                    done = true;
                }
                if ((pressed & GamepadButtons.Y) != 0) ToggleMute(sel);
                if (step != 0)
                {
                    delays[(int)sel] = Math.Clamp(delays[(int)sel] + step, 0, OutputTiming.MaxDelayMs);
                    router.SetDelay(sel, delays[(int)sel]);
                    log.Line($"surround sync: {sel} delay {delays[(int)sel]} ms (--delays {string.Join(",", delays)})");
                }
                if (pressed != GamepadButtons.None) Show();
            }
            if (!Console.IsInputRedirected && Console.KeyAvailable)
            {
                var k = Console.ReadKey(true).KeyChar;
                int step = k switch { '[' => -1, ']' => 1, '{' => -10, '}' => 10, _ => 0 };
                if (k == 'q') break;
                if (k is 'f' or 'l' or 'r') sel = k == 'f' ? SurroundOutput.Front : k == 'l' ? SurroundOutput.Left : SurroundOutput.Right;
                if (step != 0)
                {
                    delays[(int)sel] = Math.Clamp(delays[(int)sel] + step, 0, OutputTiming.MaxDelayMs);
                    router.SetDelay(sel, delays[(int)sel]);
                    Console.WriteLine($"  {sel} delay {delays[(int)sel]} ms   (--delays {string.Join(",", delays)})");
                }
                if (k == 'm')
                {
                    var t = mix.Trim(sel) with { Muted = !mix.Trim(sel).Muted };
                    mix = sel switch { SurroundOutput.Left => mix with { Left = t }, SurroundOutput.Right => mix with { Right = t }, _ => mix with { Front = t } };
                    router.SetMix(mix);
                    Console.WriteLine($"  {sel} {(t.Muted ? "muted" : "on")}");
                }
                if (k == 's') { mix = mix with { SwapSurrounds = !mix.SwapSurrounds }; router.SetMix(mix); Console.WriteLine($"  surrounds {(mix.SwapSurrounds ? "swapped" : "as wired")}"); }
            }
            if (!syncing && sw.Elapsed - lastPrint >= TimeSpan.FromSeconds(2))
            {
                lastPrint = sw.Elapsed;
                var (peaks, _) = router.Mixer!.TakePeaks();
                foreach (var st in router.Status())
                    Console.WriteLine($"  {st.Which,-5} {(st.Playing ? "on " : "OFF")} peak {Db(peaks[(int)st.Which]),6} dBFS  fill {st.FillMs,6:0.0} ms (delay {st.DelayMs})  drift {st.DriftPpm,6:0} ppm  underruns {st.Underruns}");
            }
            Thread.Sleep(20);
        }
        router.Stop();
        string final = string.Join(",", delays);
        log.Line($"surround: final delays {final}");
        Console.WriteLine($"delays: {final}");
        if (saveTo is not null) File.WriteAllText(saveTo, final);
        return 0;
    }

    private static bool pad_wanted(string[]? args) => args?.Any(a => string.Equals(a, "--pad", StringComparison.OrdinalIgnoreCase)) == true;

    [DllImport("kernel32.dll")] private static extern nint GetConsoleWindow();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hWnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);

    private static string Db(float peak) => peak <= 1e-6 ? "-inf" : (20 * Math.Log10(peak)).ToString("0.0");

    // ---- measure -------------------------------------------------------------------------------

    /// <summary>A recording with WASAPI's QPC stamp on each packet, mixed to mono.</summary>
    private sealed class Rec : IDisposable
    {
        public readonly WasapiRecorder Capture;
        public readonly List<float> Mono = [];
        public readonly List<(int Start, long Qpc)> Packets = [];
        public readonly int Rate, Channels;
        public Rec(MMDevice d, bool loopback)
        {
            var b = new WasapiRecorderBuilder().WithDevice(d).WithSharedMode().WithEventSync().WithBufferLength(20);
            if (loopback) b = b.WithLoopbackCapture();
            Capture = b.Build();
            Rate = Capture.WaveFormat.SampleRate;
            Channels = Capture.WaveFormat.Channels;
            Capture.DataAvailable += (buffer, flags, _, qpc) =>
            {
                var f = MemoryMarshal.Cast<byte, float>(buffer);
                bool silent = (Convert.ToInt32(flags) & 0x2) != 0;
                lock (Mono)
                {
                    Packets.Add((Mono.Count, qpc));
                    for (int i = 0; i + Channels <= f.Length; i += Channels)
                    {
                        float v = 0;
                        if (!silent) for (int c = 0; c < Channels; c++) v += f[i + c];
                        Mono.Add(v);
                    }
                }
            };
        }
        // A packet can come with no time: those are skipped.
        private List<(int Start, long Qpc)> Timed() { lock (Mono) return Packets.Where(x => x.Qpc > 0).ToList(); }

        /// <summary>
        /// The straight line through every packet's (first sample, QPC time): a single packet's stamp
        /// jitters by several ms, the line through hundreds does not.
        /// </summary>
        private (double At0, double MsPerSample) Line()
        {
            var t = Timed();
            if (t.Count == 0) return (double.NaN, 1000.0 / Rate);
            if (t.Count == 1) return (t[0].Qpc / 10_000.0 - t[0].Start * 1000.0 / Rate, 1000.0 / Rate);
            double mx = t.Average(x => (double)x.Start), my = t.Average(x => x.Qpc / 10_000.0);
            double sxy = t.Sum(x => (x.Start - mx) * (x.Qpc / 10_000.0 - my)), sxx = t.Sum(x => (x.Start - mx) * (x.Start - mx));
            double slope = sxx > 0 ? sxy / sxx : 1000.0 / Rate;
            return (my - slope * mx, slope);
        }

        /// <summary>QPC time (ms) of sample <paramref name="i"/>.</summary>
        public double Ms(int i) { var (a0, k) = Line(); return a0 + i * k; }

        /// <summary>The sample at QPC time <paramref name="ms"/>.</summary>
        public int At(double ms) { var (a0, k) = Line(); return double.IsNaN(a0) ? 0 : (int)((ms - a0) / k); }

        public void Dispose() => Capture.Dispose();
    }

    /// <summary>Plays the sweep every <paramref name="everyMs"/> ms, <paramref name="count"/> times, after a lead-in of very quiet noise (wakes a sleeping Bluetooth speaker).</summary>
    private sealed class SweepProvider(int rate, int channels, float[] sweep, int count, int everyMs, int leadMs) : IWaveProvider
    {
        private long _n;
        private readonly Random _r = new(3);
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
        public bool Done => _n > (long)rate * (leadMs + everyMs * (long)count) / 1000;
        public int Read(Span<byte> buffer)
        {
            var f = MemoryMarshal.Cast<byte, float>(buffer);
            long lead = (long)rate * leadMs / 1000, period = (long)rate * everyMs / 1000;
            for (int i = 0; i < f.Length / channels; i++, _n++)
            {
                float v = (float)((_r.NextDouble() - 0.5) * 0.0005); // inaudible, keeps the link awake
                if (_n >= lead)
                {
                    long k = (_n - lead) / period, p = (_n - lead) % period;
                    if (k < count && p < sweep.Length) v = sweep[p];
                }
                for (int c = 0; c < channels; c++) f[i * channels + c] = v;
            }
            return buffer.Length;
        }
    }

    private static int Measure(bool live, Func<string, string?> opt, ILogger log)
    {
        var all = Active();
        var devices = (opt("devices") ?? "Game Room speaker;Realtek").Split(';').Select(p => Find(all, p.Trim())).ToList();
        var en = new MMDeviceEnumerator();
        var mics = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
        var mic = opt("mic") is { } m
            ? mics.FirstOrDefault(d => d.FriendlyName.Contains(m, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("no microphone matching " + m)
            : en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        int repeats = int.TryParse(opt("repeats"), out int r) ? Math.Clamp(r, 2, 20) : 5;
        double level = double.TryParse(opt("level"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lv) ? Math.Clamp(lv, 0.05, 1) : 0.4;
        if (!live)
        {
            Console.WriteLine($"would play {repeats} short sweeps on each of: {string.Join(", ", devices.Select(d => d.FriendlyName))}, heard by {mic.FriendlyName} (add --live)");
            return 0;
        }
        Console.WriteLine($"microphone: {mic.FriendlyName}");
        log.Line($"surround measure: microphone {mic.FriendlyName}; devices {string.Join(", ", devices.Select(d => d.FriendlyName))}");

        using var micRec = new Rec(mic, loopback: false);
        micRec.Capture.StartRecording();
        var results = new List<(string Name, double Median, double Min, double Max, int Heard)>();
        foreach (var dev in devices)
        {
            using var loop = new Rec(dev, loopback: true);
            var (ch, rate, _) = Format(dev);
            var sweep = ChirpTiming.Chirp(rate, level: level);
            var src = new SweepProvider(rate, ch, sweep, repeats, everyMs: 2500, leadMs: 1500);
            loop.Capture.StartRecording();
            using (var o = new WasapiOut(dev, AudioClientShareMode.Shared, true, 30))
            {
                o.Init(src);
                o.Play();
                Console.WriteLine($"  {dev.FriendlyName}: {repeats} sweeps...");
                var sw = Stopwatch.StartNew();
                while (!src.Done && sw.Elapsed.TotalSeconds < 30) Thread.Sleep(50);
                Thread.Sleep(500);
                o.Stop();
            }
            loop.Capture.StopRecording();
            Thread.Sleep(2500); // the microphone keeps listening: a slow speaker's last sweep is still arriving

            // Each sweep as Windows sent it (loopback), then where the microphone heard it.
            float[] sent; lock (loop.Mono) sent = [.. loop.Mono];
            float[] heard; lock (micRec.Mono) heard = [.. micRec.Mono];
            var micSweep = ChirpTiming.Chirp(micRec.Rate);
            var delays = new List<double>();
            int search = 0;
            for (int k = 0; k < repeats; k++)
            {
                // One sweep at a time: the next one is somewhere in the next 2.5 s period, and every
                // sweep matches equally well, so a longer window would find any of them.
                int window = k == 0 ? rate * 4 + rate * 2500 / 1000 : rate * 2 / 5;
                var (si, _, sc) = ChirpTiming.FindOnset(sent, sweep, search, search + window);
                if (si < 0 || sc < 5) break;
                search = si + rate * 2500 / 1000 - rate / 5;
                double sentMs = loop.Ms(si);
                int from = micRec.At(sentMs - 20), to = micRec.At(sentMs + 2400);
                if (Environment.GetEnvironmentVariable("MARU_SURROUND_TRACE") == "1")
                    Console.WriteLine($"    trace: sent at sample {si} = {sentMs:0.0} ms; mic {heard.Length} samples {micRec.Ms(0):0.0} to {micRec.Ms(heard.Length - 1):0.0} ms; window {from}..{to}");
                var (mi, peak, clarity) = ChirpTiming.FindOnset(heard, micSweep, from, to);
                double ms = micRec.Ms(mi) - sentMs;
                bool ok = mi >= 0 && clarity >= 4 && peak >= 0.1;
                Console.WriteLine($"    sweep {k + 1}: {(ok ? $"{ms:0.0} ms" : $"not heard clearly (best guess {ms:0} ms)")}  (match {peak:0.00}, clarity {clarity:0.0})");
                if (ok) delays.Add(ms);
            }
            if (delays.Count == 0) { results.Add((dev.FriendlyName, double.NaN, 0, 0, 0)); continue; }
            delays.Sort();
            results.Add((dev.FriendlyName, delays[delays.Count / 2], delays[0], delays[^1], delays.Count));
        }
        micRec.Capture.StopRecording();

        Console.WriteLine("\nmeasured in the room (from Windows' audio engine to the microphone; the microphone's own few ms are in every figure):");
        foreach (var x in results)
            Console.WriteLine(double.IsNaN(x.Median)
                ? $"  {x.Name}: not heard (is it on, turned up, and in range of the microphone?)"
                : $"  {x.Name}: {x.Median:0} ms (spread {x.Min:0} to {x.Max:0}, {x.Heard} sweeps heard)");
        var good = results.Where(x => !double.IsNaN(x.Median)).ToList();
        if (good.Count >= 2)
        {
            double slowest = good.Max(x => x.Median);
            Console.WriteLine("to line them up, add:");
            foreach (var x in good) Console.WriteLine($"  {x.Name}: +{slowest - x.Median:0} ms");
        }
        foreach (var x in results) log.Line($"surround measure: {x.Name}: {(double.IsNaN(x.Median) ? "not heard" : $"{x.Median:0} ms ({x.Min:0} to {x.Max:0}, {x.Heard} heard)")}");
        return good.Count == results.Count ? 0 : 1;
    }

    /// <summary>Sweeps through the router: rising on <paramref name="frontBus"/> (front), falling on SR (right) half a period later, so the two are told apart.</summary>
    private sealed class RouterSweepSource(int rate, float[] up, float[] down, int periodMs, int frontBus) : ISurroundSource
    {
        private long _n;
        public int Channels => 6;
        public int SampleRate => rate;
        public uint ChannelMask => SurroundLayout.FivePointOneSide;
        public void Fill(Span<float> buf, int frames)
        {
            long period = (long)rate * periodMs / 1000, half = period / 2;
            buf[..(frames * 6)].Clear();
            for (int f = 0; f < frames; f++, _n++)
            {
                long p = _n % period;
                if (p < up.Length) buf[f * 6 + frontBus] = up[p];
                else if (p >= half && p - half < down.Length) buf[f * 6 + 5] = down[p - half];
            }
        }
    }

    private static List<(double Ms, double Peak)> Heard(Rec rec, float[] heard, float[] reference)
    {
        var found = new List<(double, double)>();
        int rate = rec.Rate, at = 0;
        while (at < heard.Length - reference.Length)
        {
            var (i, peak, clarity) = ChirpTiming.FindOnset(heard, reference, at, at + rate);
            if (i >= 0 && clarity >= 4 && peak >= 0.08) { found.Add((rec.Ms(i), peak)); at = i + rate * 3 / 4; }
            else at += rate * 3 / 4;
        }
        return found;
    }

    private static int MeasureRouter(bool live, Func<string, string?> opt, bool dolby, ILogger log)
    {
        var all = Active();
        var front = Find(all, opt("front") ?? throw new InvalidOperationException("--front <device> is needed"));
        var right = Find(all, opt("right") ?? "Realtek");
        int repeats = int.TryParse(opt("repeats"), out int r) ? Math.Clamp(r, 2, 20) : 6;
        if (!live)
        {
            Console.WriteLine($"would sweep the centre on {front.FriendlyName}{(dolby ? " (Dolby Digital)" : "")} and the right surround on {right.FriendlyName} (add --live)");
            return 0;
        }
        var en = new MMDeviceEnumerator();
        var mic = opt("mic") is { } m
            ? en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).First(d => d.FriendlyName.Contains(m, StringComparison.OrdinalIgnoreCase))
            : en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        const int period = 2500;
        // The centre: on a Dolby Digital front it is the soundbar's own centre speaker; on stereo, both sides.
        var src = new RouterSweepSource(48000, ChirpTiming.Chirp(48000, level: 0.8), ChirpTiming.Chirp(48000, fromHz: 6000, toHz: 400, level: 0.8), period, (int)SurroundBus.Centre);
        Console.WriteLine($"microphone: {mic.FriendlyName}; front {front.FriendlyName}{(dolby ? " as Dolby Digital 5.1" : " as stereo")}; right {right.FriendlyName}");
        using var micRec = new Rec(mic, loopback: false);
        micRec.Capture.StartRecording();
        string dd = "";
        using (var router = new SurroundRouter(new SurroundRouterOptions
        {
            FrontId = front.ID, RightId = right.ID, Source = src,
            Mix = new SurroundMix { HeadroomDb = 0 },
            FrontDolbyDigitalFfmpeg = dolby ? Ffmpeg() : "",
        }, log))
        {
            router.Start();
            Thread.Sleep(1500 + period * repeats);
            dd = router.DolbyDigitalStatus() ?? "";
            router.Stop();
        }
        Thread.Sleep(1000);
        micRec.Capture.StopRecording();
        float[] heard; lock (micRec.Mono) heard = [.. micRec.Mono];
        var up = Heard(micRec, heard, ChirpTiming.Chirp(micRec.Rate));
        var down = Heard(micRec, heard, ChirpTiming.Chirp(micRec.Rate, fromHz: 6000, toHz: 400));
        // A rising sweep matches the falling one a little too: where both found the same sound, the better match names it.
        var fronts = up.Where(u => !down.Any(d => Math.Abs(d.Ms - u.Ms) < 150 && d.Peak > u.Peak)).Select(u => u.Ms).ToList();
        var rights = down.Where(d => !up.Any(u => Math.Abs(d.Ms - u.Ms) < 150 && u.Peak >= d.Peak)).Select(d => d.Ms).ToList();
        // Each front sweep's right sweep was sent half a period after it: front lateness = half - (right - front).
        var diffs = new List<double>();
        foreach (double f in fronts)
        {
            var near = rights.Where(x => Math.Abs(x - f - period / 2.0) < 1000).ToList();
            if (near.Count == 0) continue;
            double tr = near.OrderBy(x => Math.Abs(x - f - period / 2.0)).First();
            diffs.Add(period / 2.0 - (tr - f));
        }
        if (Environment.GetEnvironmentVariable("MARU_SURROUND_TRACE") == "1")
            Console.WriteLine($"    trace: {fronts.Count} front sweeps, {rights.Count} right sweeps; {dd}");
        if (diffs.Count == 0) { Console.WriteLine($"no sweep pairs heard ({fronts.Count} front, {rights.Count} right)"); return 1; }
        diffs.Sort();
        double med = diffs[diffs.Count / 2];
        Console.WriteLine($"front ({(dolby ? "Dolby Digital" : "stereo")}) is {med:0} ms later than the right surround (spread {diffs[0]:0} to {diffs[^1]:0}, {diffs.Count} pairs)");
        log.Line($"surround measure (router): front {front.FriendlyName} {(dolby ? "Dolby Digital" : "stereo")} {med:0} ms later than right {right.FriendlyName} ({diffs.Count} pairs)");
        return 0;
    }

    // ---- selftest ------------------------------------------------------------------------------

    /// <summary>Loopback of one output, with the QPC time WASAPI gives each packet, for the self test.</summary>
    private sealed class Tap : IDisposable
    {
        public readonly WasapiRecorder Capture;
        public readonly List<float[]> Frames = [];
        /// <summary>Each packet's first frame and its capture time (QPC, 100 ns units).</summary>
        public readonly List<(int StartFrame, long Qpc)> Packets = [];
        public int Channels, Rate;
        public Tap(MMDevice d)
        {
            Capture = new WasapiRecorderBuilder().WithDevice(d).WithSharedMode().WithLoopbackCapture().WithEventSync().WithBufferLength(20).Build();
            Channels = Capture.WaveFormat.Channels;
            Rate = Capture.WaveFormat.SampleRate;
            Capture.DataAvailable += (buffer, _, _, qpc) =>
            {
                var f = MemoryMarshal.Cast<byte, float>(buffer);
                lock (Frames)
                {
                    Packets.Add((Frames.Count, qpc));
                    for (int i = 0; i + Channels <= f.Length; i += Channels) Frames.Add(f.Slice(i, Channels).ToArray());
                }
            };
        }
        public void Dispose() => Capture.Dispose();
    }

    private static int SelfTest(ILogger log, string? outputs)
    {
        var all = Active();
        List<MMDevice> picks;
        if (outputs is not null) picks = outputs.Split(';').Select(p => Find(all, p.Trim())).ToList();
        else picks = all.Where(d => SilentNames.Any(n => d.FriendlyName.Contains(n, StringComparison.OrdinalIgnoreCase))).Take(3).ToList();
        if (picks.Count < 3)
        {
            Console.WriteLine("the self test needs three silent playback devices (Steam Streaming Speakers and the like); found: " +
                              string.Join(", ", picks.Select(p => p.FriendlyName)) + ". Name three with --outputs \"a;b;c\".");
            return 1;
        }
        Console.WriteLine($"self test on silent devices:\n  front {picks[0].FriendlyName}\n  left  {picks[1].FriendlyName}\n  right {picks[2].FriendlyName}");
        log.Line($"surround selftest: front {picks[0].FriendlyName}, left {picks[1].FriendlyName}, right {picks[2].FriendlyName}");
        bool ok = true;

        // 1. Routing: six tones at once, one frequency per channel; which frequencies reach which output.
        double[] hz = [300, 500, 700, 60, 1100, 1300];
        string[] names = ["FL", "FR", "C", "LFE", "SL", "SR"];
        var taps = Record(picks, new ToneSource(48000, hz, 0.1), [0, 0, 0], TimeSpan.FromSeconds(3), log);
        string[] outNames = ["front", "left", "right"];
        bool[][] expect =
        [
            [true, true, true, true, false, false],
            [false, false, false, false, true, false],
            [false, false, false, false, false, true],
        ];
        Console.WriteLine("\n1. routing (level of each source channel on each output, dB; '-' = below -60):");
        Console.WriteLine("            " + string.Join("", names.Select(n => n.PadLeft(8))));
        for (int o = 0; o < 3; o++)
        {
            var t = taps[o];
            var line = new List<string>();
            for (int c = 0; c < 6; c++)
            {
                double db = new[] { 0.999, 0.9995, 1.0, 1.0005, 1.001 }.Max(k => Goertzel(t, hz[c] * k));
                bool present = db > -40;
                if (present != expect[o][c]) ok = false;
                line.Add((db < -60 ? "-" : db.ToString("0")) + (present == expect[o][c] ? " " : "!"));
            }
            Console.WriteLine($"  {outNames[o],-8}  " + string.Join("", line.Select(s => s.PadLeft(8))) +
                              $"   ({t.Channels} ch, {t.Frames.Count / (double)t.Rate:0.0} s recorded)");
        }

        // 2. Delays: clicks on every channel, the outputs delayed 0 / 120 / 250 ms; where the clicks land.
        int[] set = [0, 120, 250];
        taps = Record(picks, new ClickSource(48000, 500, 0.5), set, TimeSpan.FromSeconds(6), log);
        var onsets = taps.Select(Onsets).ToList();
        Console.WriteLine("\n2. delays (front 0, left 120, right 250 ms; router timing from each device's QPC-stamped loopback, not what the room hears):");
        for (int o = 1; o < 3; o++)
        {
            var diffs = new List<double>();
            foreach (double a in onsets[0])
            {
                var near = onsets[o].Where(b => b - a > -100 && b - a < 400).ToList();
                if (near.Count > 0) diffs.Add(near.OrderBy(b => Math.Abs(b - a - set[o])).First() - a);
            }
            if (diffs.Count == 0) { Console.WriteLine($"  {outNames[o]}: no clicks matched"); ok = false; continue; }
            diffs.Sort();
            double median = diffs[diffs.Count / 2];
            bool good = Math.Abs(median - set[o]) <= 5;
            ok &= good;
            Console.WriteLine($"  {outNames[o]} after front: {median:0} ms (set {set[o]}), spread {diffs[0]:0} to {diffs[^1]:0} ms {(good ? "" : "!")}");
        }

        Console.WriteLine(ok ? "\nself test passed" : "\nself test FAILED (marked !)");
        log.Line("surround selftest: " + (ok ? "passed" : "failed"));
        return ok ? 0 : 1;
    }

    private static List<Tap> Record(List<MMDevice> picks, ISurroundSource src, int[] delays, TimeSpan length, ILogger log)
    {
        var taps = picks.Select(p => new Tap(p)).ToList();
        foreach (var t in taps) t.Capture.StartRecording();
        using (var router = new SurroundRouter(new SurroundRouterOptions
        {
            FrontId = picks[0].ID, LeftId = picks[1].ID, RightId = picks[2].ID,
            FrontDelayMs = delays[0], LeftDelayMs = delays[1], RightDelayMs = delays[2],
            Mix = new SurroundMix { HeadroomDb = 0 }, Source = src,
        }, log))
        {
            router.Start();
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < length)
            {
                Thread.Sleep(500);
                if (Environment.GetEnvironmentVariable("MARU_SURROUND_TRACE") == "1")
                    Console.WriteLine("    " + string.Join(" | ", router.Status().Select(st => $"{st.Which} fill {st.FillMs:0.0} drift {st.DriftPpm:0} ppm u{st.Underruns}")));
            }
            router.Stop();
        }
        Thread.Sleep(200);
        foreach (var t in taps) t.Capture.StopRecording();
        Thread.Sleep(200);
        return taps;
    }

    /// <summary>Level of one frequency in a recording (all channels summed), in dB against a full-scale sine.</summary>
    private static double Goertzel(Tap t, double hz)
    {
        List<float[]> frames;
        lock (t.Frames) frames = t.Frames.Skip(t.Rate / 2).ToList(); // skip the start-up
        int n = frames.Count;
        if (n == 0) return -999;
        double k = 2 * Math.Cos(2 * Math.PI * hz / t.Rate), s1 = 0, s2 = 0;
        foreach (var f in frames)
        {
            double x = f.Average();
            double s0 = x + k * s1 - s2;
            s2 = s1; s1 = s0;
        }
        double power = s1 * s1 + s2 * s2 - k * s1 * s2;
        double amp = 2 * Math.Sqrt(Math.Max(power, 0)) / n;
        return 20 * Math.Log10(Math.Max(amp, 1e-9));
    }

    /// <summary>When each click started, in ms of the QPC clock WASAPI stamps packets with (the same clock for every device).</summary>
    private static List<double> Onsets(Tap t)
    {
        var res = new List<double>();
        List<float[]> frames; List<(int StartFrame, long Qpc)> packets;
        lock (t.Frames) { frames = t.Frames.ToList(); packets = t.Packets.ToList(); }
        long lastOn = -t.Rate;
        int p = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i].Max(Math.Abs) < 0.05 || i - lastOn < t.Rate / 10) continue;
            lastOn = i;
            while (p + 1 < packets.Count && packets[p + 1].StartFrame <= i) p++;
            if (packets.Count == 0) break;
            res.Add(packets[p].Qpc / 10_000.0 + (i - packets[p].StartFrame) * 1000.0 / t.Rate);
        }
        return res;
    }
}
