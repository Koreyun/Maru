using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Couch.Core.Power;
using Couch.Platform.Windows.Input;

namespace Couch.Platform.Windows.Performance;

/// <summary>
/// The processor's boost mode and lowest state in Windows' power plan, through powercfg (the
/// same values Control Panel's Power Options edit; the boost mode is one of its hidden ones).
/// Plugged-in (AC) values only: this is a desktop PC. Nothing about fans or the firmware's
/// thermal protection is read or written.
/// </summary>
public sealed partial class WindowsProcessorPower : IProcessorPower
{
    private const string Processor = "54533251-82be-4824-96c1-47b60b740d00"; // SUB_PROCESSOR
    private const string BoostMode = "be337238-0d82-4146-a960-4f3749d470c7"; // PERFBOOSTMODE
    private const string MinState = "893dee8e-2bef-41e0-89c6-b55d0929964c"; // PROCTHROTTLEMIN

    public ProcessorLimits? Read()
    {
        if (ActiveScheme() is not { } scheme) return null;
        // /qh shows hidden settings too (the boost mode is one).
        int? boost = WindowsIdle.ParsePowercfg(Run($"/qh {scheme} {Processor} {BoostMode}") ?? "");
        int? min = WindowsIdle.ParsePowercfg(Run($"/qh {scheme} {Processor} {MinState}") ?? "");
        return boost is { } b && min is { } m ? new ProcessorLimits(scheme, b, m) : null;
    }

    public bool Apply(ProcessorLimits limits)
    {
        if (!Guid.TryParse(limits.Scheme, out var g)) return false;
        string scheme = g.ToString("D");
        bool ok = Run($"/setacvalueindex {scheme} {Processor} {BoostMode} {limits.BoostMode.ToString(CultureInfo.InvariantCulture)}") is not null
               && Run($"/setacvalueindex {scheme} {Processor} {MinState} {limits.MinPercent.ToString(CultureInfo.InvariantCulture)}") is not null;
        // A changed value of the active plan takes effect once the plan is set active again.
        if (ok && string.Equals(ActiveScheme(), scheme, StringComparison.OrdinalIgnoreCase))
            ok = Run($"/setactive {scheme}") is not null;
        return ok;
    }

    /// <summary>The active plan's GUID from "Power Scheme GUID: 8c5e7fda-... (High performance)".</summary>
    public static string? ParseScheme(string output)
    {
        var m = SchemeGuid().Match(output);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    private static string? ActiveScheme() => Run("/getactivescheme") is { } o ? ParseScheme(o) : null;

    /// <summary>powercfg's output, or null when it failed (a non-zero exit, or it did not finish).</summary>
    private static string? Run(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("powercfg", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var stderr = p.StandardError.ReadToEndAsync();
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return null; }
            _ = stderr.Result;
            return p.ExitCode == 0 ? output : null;
        }
        catch { return null; }
    }

    // Not by the words before it: they follow the language of Windows ("GUID des Energieschemas: ...").
    [GeneratedRegex(@"\b([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})")]
    private static partial Regex SchemeGuid();
}
