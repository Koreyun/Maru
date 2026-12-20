using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Couch.Core.Ipc;
using Couch.Core.Logging;
using Couch.Core.Remote;
using Serilog;

namespace Couch.Shell.Pages.Settings;

/// <summary>
/// What Settings needs for the phone remote: the paired
/// phones (read from phone-remote.json, removed there), a pairing code from the agent, which
/// serves the page, and the one step that changes Windows when the switch is turned on or off.
/// Tests and screenshots use <see cref="PhoneRemoteService.Offline"/> or their own.
/// </summary>
public interface IPhoneRemote
{
    IReadOnlyList<PairedPhone> Phones();

    /// <summary>Removes a phone; its token stops working at its next press. Logged by name and id. False when it could not be removed.</summary>
    bool Revoke(PairedPhone phone);

    /// <summary>Asks the agent for a new pairing code (or why it cannot pair now).</summary>
    Task<RemotePairingCode> RequestCode();

    /// <summary>The pairing dialog closed: its code stops working.</summary>
    void EndPairing();

    /// <summary>A phone has paired (its short name), on the interface thread.</summary>
    event Action<string>? Paired;

    /// <summary>
    /// Setting PhoneRemote was switched by the person in Settings: asks Windows once (an
    /// administrator prompt) for the port and the private-network firewall rule, or to remove
    /// them (PhoneRemotePermission).
    /// </summary>
    void Switched(bool on, int port);

    /// <summary>Setting PhoneRemotePort was changed while the remote is on: Windows is asked for the new port instead of the old one.</summary>
    void PortChanged(int from, int to);
}

/// <summary>
/// Asks Windows for the phone remote's port (one administrator prompt), from the TV's settings and
/// the desk's alike. A port picked step by step is asked for once, when it has stood still.
/// </summary>
/// <param name="failed">Windows did not allow it (said on the thread that finds out).</param>
/// <param name="ask">Removes one port's permission and gives another's; null: Windows, and only in Maru.exe.</param>
public sealed class PhoneRemotePermission(ILogger log, Action failed, Func<int?, int?, bool>? ask = null, Func<TimeSpan, Task>? delay = null)
{
    /// <summary>How long a port must stand still before Windows is asked.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1.5);

    private readonly object _gate = new();
    private readonly Func<TimeSpan, Task> _delay = delay ?? Task.Delay;
    private int? _from;
    private int _change;

    public Task Switched(bool on, int port)
    {
        int? before;
        // The switch asks for the port as it is now; off, for the one Windows still has when it moved a moment ago.
        lock (_gate) { _change++; before = _from; _from = null; }
        return Task.Run(() => Ask(on ? null : before ?? port, on ? port : null));
    }

    public Task PortChanged(int from, int to)
    {
        int mine;
        lock (_gate) { _from ??= from; mine = ++_change; }
        return Task.Run(async () =>
        {
            await _delay(Settle).ConfigureAwait(false);
            int first;
            lock (_gate)
            {
                if (mine != _change || _from is not { } f) return;
                first = f;
                _from = null;
            }
            if (first != to) Ask(first, to);
        });
    }

    private void Ask(int? remove, int? allow)
    {
        if (!(ask ?? AskWindows)(remove, allow) && allow is not null) failed();
    }

    private bool AskWindows(int? remove, int? allow)
    {
        string what = allow is { } a ? $"on, port {a}" : "off";
        if (Couch.Core.TestInstance.Active)
        {
            log.Line($"remote: switched {what} in a test copy ({Couch.Core.TestInstance.Variable}): it listens on this PC only, so Windows is not asked for the port or a firewall rule");
            return true;
        }
        if (!string.Equals(System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath), Couch.Core.Brand.ShellProcess, StringComparison.OrdinalIgnoreCase))
        {
            log.Line($"remote: switched {what} outside {Couch.Core.Brand.ShellExe}; Windows is not asked");
            return true;
        }
        return !OperatingSystem.IsWindows() || Couch.Platform.Windows.Remote.WindowsRemoteNetwork.Change(remove, allow, log);
    }
}

public static class PhoneRemoteService
{
    /// <summary>No agent, no phones, nothing changed on Windows: tests, screenshots, the setup window.</summary>
    public static IPhoneRemote Offline { get; } = new OfflineRemote();

    private sealed class OfflineRemote : IPhoneRemote
    {
        public IReadOnlyList<PairedPhone> Phones() => [];
        public bool Revoke(PairedPhone phone) => false;
        public Task<RemotePairingCode> RequestCode() => Task.FromResult(new RemotePairingCode(null, null, null, AgentNeeded));
        public void EndPairing() { }
        public event Action<string>? Paired { add { } remove { } }
        public void Switched(bool on, int port) { }
        public void PortChanged(int from, int to) { }
    }

    /// <summary>What the pairing dialog says when no agent answers.</summary>
    public const string AgentNeeded = "Pairing needs " + Couch.Core.Brand.AppName + " running next to the clock. Start it, then try again.";
}

/// <summary>
/// The real one, in the full-screen shell: codes come from the agent over the pipe, the phones
/// from the data folder, and turning the switch asks Windows (never in a test copy, never in a
/// process that is not Maru.exe, so no test can reach the prompt).
/// </summary>
public sealed class AgentPhoneRemote : IPhoneRemote
{
    /// <summary>How long Pair a phone waits for the agent's code.</summary>
    public static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(5);

    private readonly Host.ShellHost _host;
    private readonly PairedPhones _phones;
    private readonly ILogger _log;
    private readonly PhoneRemotePermission _permission;
    private TaskCompletionSource<RemotePairingCode>? _waiting;

    public AgentPhoneRemote(Host.ShellHost host, PairedPhones phones)
    {
        _host = host;
        _phones = phones;
        _log = host.Log;
        _permission = new PhoneRemotePermission(_log, () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            _host.Frame.ShowToast("Windows did not allow the phone remote. Turn it off and on to ask again.", Design.Controls.ToastKind.Error)));
        host.AgentMessage += m =>
        {
            switch (m)
            {
                case RemotePairingCode code:
                    _waiting?.TrySetResult(code);
                    break;
                case RemotePaired paired:
                    _log.Line($"remote: the agent says a phone paired ({paired.PhoneName})");
                    Paired?.Invoke(paired.PhoneName);
                    break;
            }
        };
    }

    public event Action<string>? Paired;

    public IReadOnlyList<PairedPhone> Phones() => _phones.All;

    public bool Revoke(PairedPhone phone)
    {
        bool done;
        try { done = _phones.Revoke(phone.Id); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _log.Warn($"remote: the phone {phone.Name} (id {phone.Id}) could not be removed: {ex.Message}; it is still paired");
            return false;
        }
        _log.Line(done ? $"remote: removed the phone {phone.Name} (id {phone.Id}); it can no longer press anything" : $"remote: the phone {phone.Name} (id {phone.Id}) was already gone");
        return true;
    }

    public async Task<RemotePairingCode> RequestCode()
    {
        var waiting = _waiting = new TaskCompletionSource<RemotePairingCode>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!await _host.SendToAgent(new RemotePairingRequest()))
            return new RemotePairingCode(null, null, null, PhoneRemoteService.AgentNeeded);
        var done = await Task.WhenAny(waiting.Task, Task.Delay(AnswerWait));
        return done == waiting.Task ? waiting.Task.Result : new RemotePairingCode(null, null, null, PhoneRemoteService.AgentNeeded);
    }

    public void EndPairing() => _ = _host.SendToAgent(new RemotePairingEnd());

    public void Switched(bool on, int port) => _ = _permission.Switched(on, port);

    public void PortChanged(int from, int to) => _ = _permission.PortChanged(from, to);
}
