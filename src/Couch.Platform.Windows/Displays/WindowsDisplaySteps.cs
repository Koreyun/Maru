using Couch.Core.Displays;
using Couch.Core.Logging;
using Couch.Core.Session;
using Serilog;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;

namespace Couch.Platform.Windows.Displays;

/// <summary>
/// The step-by-step screen switch (enable, disable, main screen, save and load a layout) with
/// Windows' own display settings: QueryDisplayConfig reads every path a graphics card offers,
/// DisplayStepPlanner decides which to use, and SetDisplayConfig applies them in one go, after
/// asking Windows to check the result first (SDC_VALIDATE). Replaces NirSoft MultiMonitorTool,
/// which the prototype ran for these steps; the commands and the .cfg layout files are the same.
/// </summary>
public sealed unsafe class WindowsDisplaySteps(ILogger log, bool checkOnly = false) : IDisplaySteps
{
    private const uint PathActive = 0x1;               // DISPLAYCONFIG_PATH_ACTIVE
    private const uint ModeIdxInvalid = 0xffffffff;    // DISPLAYCONFIG_PATH_MODE_IDX_INVALID
    private const int GetSourceName = 1, GetSourceNameSize = 84;
    private const int GetTargetName = 2, GetTargetNameSize = 420;

    private const SET_DISPLAY_CONFIG_FLAGS Supplied =
        SET_DISPLAY_CONFIG_FLAGS.SDC_USE_SUPPLIED_DISPLAY_CONFIG | SET_DISPLAY_CONFIG_FLAGS.SDC_ALLOW_CHANGES;

    public bool Available => true;

    public string Name => "Windows display settings";

    /// <summary>The result of the last step: 0 ok, else the Windows error; null when nothing was applied.</summary>
    public int? LastResult { get; private set; }

    public void Run(string arguments)
    {
        LastResult = null;
        var cmd = DisplayStepCommand.Parse(arguments);
        if (cmd is null) { log.Line($"display step: cannot read '{arguments}'"); return; }
        var q = Query();
        if (q is null) { log.Line($"display step {arguments}: Windows did not list the screens"); return; }
        var model = Describe(q.Value);

        DisplayStepPlan plan;
        switch (cmd.Verb)
        {
            case "enable": plan = DisplayStepPlanner.Enable(model, cmd.Args); break;
            case "disable": plan = DisplayStepPlanner.Disable(model, cmd.Args); break;
            case "setprimary" when cmd.Args.Count > 0: plan = DisplayStepPlanner.SetPrimary(model, cmd.Args[0]); break;
            case "saveconfig" when cmd.Args.Count > 0:
                SaveConfig(cmd.Args[0], model);
                return;
            case "loadconfig" when cmd.Args.Count > 0:
                string file = cmd.Args[0];
                if (!File.Exists(file)) { log.Line($"display step: no layout file at {file}"); return; }
                plan = DisplayStepPlanner.Load(model, MonitorLayoutFile.Parse(File.ReadAllText(file)));
                break;
            default:
                log.Line($"display step: unknown command '{arguments}'");
                return;
        }

        if (plan.Paths is null) { log.Line($"display step {arguments}: nothing to do ({plan.Note})"); return; }
        log.Line($"display step {arguments}: before: {DisplayStepPlanner.Describe(model, model.Where(p => p.Active).Select(p => new WantedPath(p.Index, new Placement(p.X, p.Y, p.Width, p.Height, p.Frequency, p.Orientation))).ToList())}");
        log.Line($"display step {arguments}: {plan.Note}; applying: {DisplayStepPlanner.Describe(model, plan.Paths)}");
        LastResult = Apply(q.Value, model, plan.Paths);
    }

    private void SaveConfig(string file, IReadOnlyList<DisplayPath> model)
    {
        var layout = DisplayStepPlanner.Save(model);
        if (checkOnly) { log.Line($"display step: would save {layout.Count(m => m.On)} screens to {file}"); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file, MonitorLayoutFile.Format(layout));
        log.Line($"display step: saved {layout.Count(m => m.On)} screens to {file}");
    }

    // ---- reading ----

    private readonly record struct Config(DISPLAYCONFIG_PATH_INFO[] Paths, DISPLAYCONFIG_MODE_INFO[] Modes);

    private static Config? Query()
    {
        const QUERY_DISPLAY_CONFIG_FLAGS all = QUERY_DISPLAY_CONFIG_FLAGS.QDC_ALL_PATHS;
        // The list can change between asking its size and reading it; try a few times.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (PInvoke.GetDisplayConfigBufferSizes(all, out uint numPaths, out uint numModes) != WIN32_ERROR.ERROR_SUCCESS) return null;
            var paths = new DISPLAYCONFIG_PATH_INFO[numPaths];
            var modes = new DISPLAYCONFIG_MODE_INFO[numModes];
            WIN32_ERROR r;
            fixed (DISPLAYCONFIG_PATH_INFO* p = paths)
            fixed (DISPLAYCONFIG_MODE_INFO* m = modes)
                r = PInvoke.QueryDisplayConfig(all, &numPaths, p, &numModes, m, null);
            if (r == WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER) continue;
            if (r != WIN32_ERROR.ERROR_SUCCESS) return null;
            return new Config(paths[..(int)numPaths], modes[..(int)numModes]);
        }
        return null;
    }

    private static long Luid(LUID l) => ((long)l.HighPart << 32) | l.LowPart;

    private static List<DisplayPath> Describe(Config q)
    {
        var targetNames = new Dictionary<(long, uint), (string ShortId, string DevicePath)>();
        var sourceNames = new Dictionary<(long, uint), string>();
        var list = new List<DisplayPath>(q.Paths.Length);
        for (int i = 0; i < q.Paths.Length; i++)
        {
            var path = q.Paths[i];
            var s = path.sourceInfo;
            var t = path.targetInfo;
            long adapter = Luid(t.adapterId);
            bool active = (path.flags & PathActive) != 0;
            bool available = t.targetAvailable != 0;

            if (!targetNames.TryGetValue((adapter, t.id), out var target))
                targetNames[(adapter, t.id)] = target = available ? TargetName(adapter, t.id) : ("", "");
            long sourceAdapter = Luid(s.adapterId);
            if (!sourceNames.TryGetValue((sourceAdapter, s.id), out var sourceName))
                sourceNames[(sourceAdapter, s.id)] = sourceName = SourceName(sourceAdapter, s.id);

            int x = 0, y = 0, w = 0, h = 0, hz = 0;
            DISPLAYCONFIG_RATIONAL rate = t.refreshRate;
            uint si = s.Anonymous.modeInfoIdx, ti = t.Anonymous.modeInfoIdx;
            if (active && si < q.Modes.Length && q.Modes[si].infoType == DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
            {
                var sm = q.Modes[si].Anonymous.sourceMode;
                x = sm.position.x; y = sm.position.y; w = (int)sm.width; h = (int)sm.height;
            }
            if (active && ti < q.Modes.Length && q.Modes[ti].infoType == DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
                hz = Hz(rate = q.Modes[ti].Anonymous.targetMode.targetVideoSignalInfo.vSyncFreq);
            if (active && hz == 0) hz = Hz(rate = t.refreshRate);
            int turn = active && (int)t.rotation is >= 1 and <= 4 ? (int)t.rotation - 1 : 0;

            list.Add(new DisplayPath(i, adapter, s.id, t.id, active, available, target.ShortId, target.DevicePath, sourceName, x, y, w, h, hz, turn)
            {
                Ntsc = hz > 0 ? DisplayRate.IsNtsc(rate.Numerator, rate.Denominator) : null,
            });
        }
        return list;
    }

    private static int Hz(DISPLAYCONFIG_RATIONAL r) =>
        r.Denominator == 0 ? 0 : (int)Math.Round((double)r.Numerator / r.Denominator);

    private static void Packet(byte* pk, int length, int type, long adapter, uint id)
    {
        new Span<byte>(pk, length).Clear();
        *(int*)(pk + 0) = type;
        *(int*)(pk + 4) = length;
        *(long*)(pk + 8) = adapter;
        *(uint*)(pk + 16) = id;
    }

    /// <summary>
    /// DISPLAYCONFIG_TARGET_DEVICE_NAME: the monitor's device path (\\?\DISPLAY#GSM5CE9#…) at
    /// byte 164; its second part is the short monitor ID.
    /// </summary>
    private static (string, string) TargetName(long adapter, uint id)
    {
        byte* pk = stackalloc byte[GetTargetNameSize];
        Packet(pk, GetTargetNameSize, GetTargetName, adapter, id);
        if (PInvoke.DisplayConfigGetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pk) != 0) return ("", "");
        string devicePath = new string((char*)(pk + 164)).Trim();
        var parts = devicePath.Split('#');
        return (parts.Length > 1 ? parts[1] : "", devicePath);
    }

    /// <summary>DISPLAYCONFIG_SOURCE_DEVICE_NAME: the output name (\\.\DISPLAY1) at byte 20.</summary>
    private static string SourceName(long adapter, uint id)
    {
        byte* pk = stackalloc byte[GetSourceNameSize];
        Packet(pk, GetSourceNameSize, GetSourceName, adapter, id);
        if (PInvoke.DisplayConfigGetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pk) != 0) return "";
        return new string((char*)(pk + 20)).Trim();
    }

    // ---- applying ----

    private int Apply(Config q, IReadOnlyList<DisplayPath> model, IReadOnlyList<WantedPath> wanted)
    {
        var paths = new List<DISPLAYCONFIG_PATH_INFO>();
        var modes = new List<DISPLAYCONFIG_MODE_INFO>();
        var modeAt = new Dictionary<(DISPLAYCONFIG_MODE_INFO_TYPE, long, uint), uint>();

        uint Add(DISPLAYCONFIG_MODE_INFO mode)
        {
            var key = (mode.infoType, Luid(mode.adapterId), mode.id);
            if (modeAt.TryGetValue(key, out uint at))
            {
                if (mode.infoType == DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE) modes[(int)at] = mode;
                return at;
            }
            modes.Add(mode);
            return modeAt[key] = (uint)(modes.Count - 1);
        }

        foreach (var w in wanted)
        {
            var path = q.Paths[w.Index];
            var cur = model[w.Index];
            path.flags |= PathActive;
            uint si = path.sourceInfo.Anonymous.modeInfoIdx, ti = path.targetInfo.Anonymous.modeInfoIdx;
            bool hasSource = cur.Active && si < q.Modes.Length;
            bool hasTarget = cur.Active && ti < q.Modes.Length;
            uint newSource = ModeIdxInvalid, newTarget = ModeIdxInvalid;

            if (w.Place is { } pl)
            {
                bool sameSize = pl.Width == 0 || (pl.Width == cur.Width && pl.Height == cur.Height);
                bool sameRate = DisplayStepPlanner.SameRate(cur, pl);
                bool sameTurn = pl.Orientation < 0 || pl.Orientation == cur.Orientation;

                DISPLAYCONFIG_MODE_INFO? source = null;
                if (hasSource) source = q.Modes[si];
                else if (pl.Width > 0)
                {
                    var made = new DISPLAYCONFIG_MODE_INFO
                    {
                        infoType = DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE,
                        id = path.sourceInfo.id,
                        adapterId = path.sourceInfo.adapterId,
                    };
                    made.Anonymous.sourceMode.pixelFormat = DISPLAYCONFIG_PIXELFORMAT.DISPLAYCONFIG_PIXELFORMAT_32BPP;
                    source = made;
                }
                if (source is { } sm)
                {
                    if (!sameSize || !hasSource)
                    {
                        sm.Anonymous.sourceMode.width = (uint)pl.Width;
                        sm.Anonymous.sourceMode.height = (uint)pl.Height;
                    }
                    sm.Anonymous.sourceMode.position.x = pl.X;
                    sm.Anonymous.sourceMode.position.y = pl.Y;
                    newSource = Add(sm);
                }

                if (hasTarget && sameSize && sameRate && sameTurn) newTarget = Add(q.Modes[ti]);
                else
                {
                    // Windows picks the signal for the size asked, at the rate and turn given here.
                    if (pl.Frequency > 0)
                    {
                        var (numerator, denominator) = DisplayRate.Fraction(pl.Frequency, pl.Ntsc);
                        path.targetInfo.refreshRate = new DISPLAYCONFIG_RATIONAL { Numerator = numerator, Denominator = denominator };
                    }
                    if (pl.Orientation >= 0) path.targetInfo.rotation = (DISPLAYCONFIG_ROTATION)(pl.Orientation + 1);
                }
            }

            // A path that was off comes with blank fields; give the ones Windows insists on.
            if ((int)path.targetInfo.rotation == 0) path.targetInfo.rotation = DISPLAYCONFIG_ROTATION.DISPLAYCONFIG_ROTATION_IDENTITY;
            if ((int)path.targetInfo.scaling == 0) path.targetInfo.scaling = DISPLAYCONFIG_SCALING.DISPLAYCONFIG_SCALING_PREFERRED;
            path.sourceInfo.Anonymous.modeInfoIdx = newSource;
            path.targetInfo.Anonymous.modeInfoIdx = newTarget;
            paths.Add(path);
        }

        var pathArray = paths.ToArray();
        var modeArray = modes.Count > 0 ? modes.ToArray() : new DISPLAYCONFIG_MODE_INFO[1];
        int check, result;
        fixed (DISPLAYCONFIG_PATH_INFO* p = pathArray)
        fixed (DISPLAYCONFIG_MODE_INFO* m = modeArray)
        {
            uint modeCount = (uint)modes.Count;
            var mp = modes.Count > 0 ? m : null;
            check = PInvoke.SetDisplayConfig((uint)pathArray.Length, p, modeCount, mp, Supplied | SET_DISPLAY_CONFIG_FLAGS.SDC_VALIDATE);
            if (check != 0 || checkOnly)
            {
                log.Line($"display step: Windows' check -> {check} (0 = ok){(check != 0 ? "; not applied" : "; check only, not applied")}");
                return check;
            }
            result = PInvoke.SetDisplayConfig((uint)pathArray.Length, p, modeCount, mp,
                Supplied | SET_DISPLAY_CONFIG_FLAGS.SDC_APPLY | SET_DISPLAY_CONFIG_FLAGS.SDC_SAVE_TO_DATABASE);
        }
        var after = Query() is { } now ? Describe(now).Where(x => x.Active).ToList() : [];
        log.Line($"display step: applied -> result {result} (0 = ok); after: " +
                 DisplayStepPlanner.Describe(after, after.Select(x => new WantedPath(x.Index, new Placement(x.X, x.Y, x.Width, x.Height, x.Frequency, x.Orientation))).ToList()));
        return result;
    }
}
