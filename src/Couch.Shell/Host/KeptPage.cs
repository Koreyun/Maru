using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Couch.Shell.Host;

/// <summary>
/// A page that stays built under the pages opened from it (<see cref="IStaysUnder"/>) and that can be
/// made before anyone opens it (ReadyTabs). Everything it does only while people look at it (following
/// the library, a clock, asking Spotify) starts in <see cref="Wake"/> and ends in <see cref="Sleep"/>:
/// both run whether the page joins and leaves the window or is only covered and shown again.
/// </summary>
public abstract class KeptPage : UserControl, IStaysUnder
{
    private bool _attached, _covered;

    /// <summary>In the window and not covered.</summary>
    public bool Awake { get; private set; }

    /// <summary>The page woke (true) or went to sleep, after its own <see cref="Wake"/> or <see cref="Sleep"/>.</summary>
    public event Action<bool>? AwakeChanged;

    /// <summary>The page is on show from now on: catch up with what changed, then follow it.</summary>
    protected virtual void Wake() { }

    /// <summary>Nobody sees the page any more.</summary>
    protected virtual void Sleep() { }

    void IStaysUnder.Covered()
    {
        _covered = true;
        Update();
    }

    void IStaysUnder.ShownAgain()
    {
        _covered = false;
        Update();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Update();
        base.OnDetachedFromVisualTree(e);
    }

    private void Update()
    {
        bool awake = _attached && !_covered;
        if (awake == Awake) return;
        Awake = awake;
        if (awake) Wake();
        else Sleep();
        AwakeChanged?.Invoke(awake);
    }

    /// <summary>
    /// For a part of a page: <paramref name="changed"/> is told when it comes on screen and when it
    /// goes, also when its page is only covered and shown again.
    /// </summary>
    public static void Follow(Control part, Action<bool> changed)
    {
        KeptPage? page = null;
        part.AttachedToVisualTree += (_, _) =>
        {
            page = part.FindAncestorOfType<KeptPage>();
            if (page is not null) page.AwakeChanged += changed;
            changed(page?.Awake != false);
        };
        part.DetachedFromVisualTree += (_, _) =>
        {
            if (page is not null) page.AwakeChanged -= changed;
            page = null;
            changed(false);
        };
    }
}
