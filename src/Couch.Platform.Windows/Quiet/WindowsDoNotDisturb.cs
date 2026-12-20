using System.Runtime.InteropServices;
using Couch.Core.Session;
using Microsoft.Win32;

namespace Couch.Platform.Windows.Quiet;

/// <summary>
/// Notification banners on and off for couch mode (IDoNotDisturb).
/// Windows offers no supported call for a desktop program to turn Focus or Do not disturb on:
/// Windows.UI.Shell.FocusSessionManager.TryStartFocusSession is a Limited Access Feature (an
/// unlock token from Microsoft, tied to a packaged app's identity). So this writes the two
/// per-user switches behind Settings, System, Notifications, "Notifications" (banners from apps
/// and other senders):
///   HKCU\Software\Microsoft\Windows\CurrentVersion\PushNotifications, ToastEnabled (DWORD; 0 off)
///   HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings,
///   NOC_GLOBAL_SETTING_TOASTS_ENABLED (DWORD; 0 off)
/// Both are read first and put back exactly (a value that was not there is removed again). It
/// also reads the documented SHQueryUserNotificationState for the log, which says whether Windows
/// is holding notifications back by itself (Do not disturb, a full-screen game, quiet hours).
/// The registry alone does not take effect: Windows' notification platform reads those switches
/// when it starts, not when they change. So, unless the workaround DoNotDisturbApplyLive is off, each
/// write is
/// followed by a restart of this user's notification service (WpnUserService_*, which an
/// interactive user may stop and start; Explorer is left alone), and it is logged. The person's
/// own value is put back the same way. A restart that fails throws, so the quiet step keeps what
/// it saved and the next leave tries again.
/// </summary>
public sealed class WindowsDoNotDisturb(bool applyLive = true, Action<string>? log = null) : IDoNotDisturb
{
    private const string PushKey = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string NotificationsKey = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const string ToastEnabled = "ToastEnabled";
    private const string GlobalToasts = "NOC_GLOBAL_SETTING_TOASTS_ENABLED";

    // The saved names say which key each value lives in.
    private const string SavedPush = "PushNotifications.ToastEnabled";
    private const string SavedGlobal = "Notifications.NOC_GLOBAL_SETTING_TOASTS_ENABLED";

    public QuietReading Read()
    {
        int? push = ReadDword(PushKey, ToastEnabled);
        int? global = ReadDword(NotificationsKey, GlobalToasts);
        string saved = SavedValues.Encode([new(SavedPush, push), new(SavedGlobal, global)]);
        bool off = push == 0 && global == 0;
        return new(saved, off, $"notification banners {(off ? "off" : push == 0 || global == 0 ? "partly off" : "on")} " +
            $"({ToastEnabled} {Show(push)}, {GlobalToasts} {Show(global)}); Windows says: {WindowsSays()}");
    }

    public void TurnOn()
    {
        WriteDword(PushKey, ToastEnabled, 0);
        WriteDword(NotificationsKey, GlobalToasts, 0);
        ApplyLive("banners off");
    }

    public void Restore(string saved)
    {
        foreach (var (name, value) in SavedValues.Decode(saved))
        {
            switch (name)
            {
                case SavedPush: Put(PushKey, ToastEnabled, value); break;
                case SavedGlobal: Put(NotificationsKey, GlobalToasts, value); break;
            }
        }
        ApplyLive("banners as they were");
    }

    /// <summary>The workaround DoNotDisturbApplyLive: the notification service started again so it
    /// reads the switches now.</summary>
    private void ApplyLive(string what)
    {
        if (!applyLive)
        {
            log?.Invoke($"do not disturb: {what}: the notification service is not restarted (DoNotDisturbApplyLive off); Windows reads the switches at the next sign-in");
            return;
        }
        log?.Invoke($"do not disturb: {what}: " + NotificationService.Restart());
    }

    private static void Put(string key, string name, int? value)
    {
        if (value is { } v) { WriteDword(key, name, v); return; }
        using var k = Registry.CurrentUser.OpenSubKey(key, writable: true);
        k?.DeleteValue(name, throwOnMissingValue: false);
    }

    private static int? ReadDword(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k?.GetValue(name) is int v ? v : null;
    }

    private static void WriteDword(string key, string name, int value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(key, writable: true);
        k.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static string Show(int? v) => v is { } n ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : "not set";

    /// <summary>
    /// Something has the screen full: a full-screen program (2), a Direct3D game (3) or a
    /// full-screen app (7), as SHQueryUserNotificationState says (read only). For background work
    /// that must wait while a game plays at the desk.
    /// </summary>
    public static bool FullScreenBusy()
    {
        try { return SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 7; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>SHQueryUserNotificationState (shellapi.h, documented): read only.</summary>
    public static string WindowsSays()
    {
        try
        {
            int hr = SHQueryUserNotificationState(out int state);
            if (hr != 0) return $"unknown (0x{hr:X8})";
            return state switch
            {
                1 => "not present (locked or screen saver)",
                2 => "busy (a full-screen program)",
                3 => "a full-screen game (Direct3D)",
                4 => "presentation mode",
                5 => "accepts notifications",
                6 => "quiet time",
                7 => "a full-screen app",
                _ => $"state {state}",
            };
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return "unknown"; }
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
