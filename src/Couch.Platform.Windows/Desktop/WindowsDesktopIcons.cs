using System.Runtime.InteropServices;
using Couch.Core.Desktop;

namespace Couch.Platform.Windows.Desktop;

/// <summary>
/// The desktop's icons through Explorer's own view of the desktop (IShellWindows, IFolderView2;
/// Microsoft's shell documentation). Every call runs on its own single-threaded apartment, as the
/// shell needs, and is given up after a few seconds: an Explorer that hangs must not hold up the
/// way back to the desk.
/// </summary>
public sealed class WindowsDesktopIcons : IDesktopIcons
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    public DesktopIconsReading Read() => OnShellThread(() =>
    {
        var view = View();
        if (view.GetAutoArrange() == 0) return new DesktopIconsReading(true, []);
        return new DesktopIconsReading(false, [.. Items(view).Select(i => i.Icon)]);
    });

    public int Place(IReadOnlyList<DesktopIcon> icons) => OnShellThread(() =>
    {
        var view = View();
        var wanted = new Dictionary<string, DesktopIcon>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in icons) wanted[i.Id] = i;
        var ids = new List<nint>();
        var to = new List<Point>();
        try
        {
            view.ItemCount(AllItems, out int count);
            for (int i = 0; i < count; i++)
            {
                if (NameOf(view, i) is not { } name || !wanted.TryGetValue(name, out var icon)) continue;
                view.Item(i, out nint id);
                ids.Add(id);
                to.Add(new Point { X = icon.X, Y = icon.Y });
            }
            // All in one go: one at a time, an icon could find its place still taken by the next.
            if (ids.Count > 0) Marshal.ThrowExceptionForHR(view.SelectAndPositionItems((uint)ids.Count, [.. ids], [.. to], PositionOnly));
            return ids.Count;
        }
        finally { foreach (var id in ids) Marshal.FreeCoTaskMem(id); }
    });

    private const uint AllItems = 2;      // SVGIO_ALLVIEW
    private const uint PositionOnly = 0x80; // SVSI_POSITIONITEM

    private static IEnumerable<(int Index, DesktopIcon Icon)> Items(IFolderView2 view)
    {
        view.ItemCount(AllItems, out int count);
        for (int i = 0; i < count; i++)
        {
            if (NameOf(view, i) is not { } name) continue;
            view.Item(i, out nint id);
            Point at;
            int result;
            try { result = view.GetItemPosition(id, out at); }
            finally { Marshal.FreeCoTaskMem(id); }
            if (result == 0) yield return (i, new DesktopIcon(name, at.X, at.Y));
        }
    }

    private static string? NameOf(IFolderView2 view, int index)
    {
        var iid = typeof(IShellItem).GUID;
        if (view.GetItem(index, ref iid, out object? item) != 0 || item is not IShellItem shell) return null;
        return shell.GetDisplayName(0x80028000, out string name) == 0 ? name : null; // SIGDN_DESKTOPABSOLUTEPARSING
    }

    private static IFolderView2 View()
    {
        var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), true)!)!;
        object desktop = 0, none = null!;
        // SWC_DESKTOP, SWFO_NEEDDISPATCH
        if (windows.FindWindowSW(ref desktop, ref none, 8, out _, 1) is not IServiceProvider provider)
            throw new InvalidOperationException("Explorer has no desktop now");
        Guid browser = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), iid = typeof(IShellBrowser).GUID; // SID_STopLevelBrowser
        provider.QueryService(ref browser, ref iid, out object found);
        ((IShellBrowser)found).QueryActiveShellView(out object view);
        return (IFolderView2)view;
    }

    private static T OnShellThread<T>(Func<T> work)
    {
        T? result = default;
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { failed = ex; }
        }) { IsBackground = true, Name = "desktop icons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(Limit)) throw new TimeoutException($"Explorer did not answer within {Limit.TotalSeconds:0} s");
        if (failed is not null) throw new InvalidOperationException(failed.Message, failed);
        return result!;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IShellWindows
    {
        [DispId(0x60020008)]
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object location, [MarshalAs(UnmanagedType.Struct)] ref object root, int windowClass, out int hwnd, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        void QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object found);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(); void ContextSensitiveHelp(); void InsertMenus(); void SetMenu(); void RemoveMenus(); void SetStatusText();
        void EnableModeless(); void TranslateAccelerator(); void BrowseObject(); void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
        void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
    }

    /// <summary>IFolderView2 with IFolderView's members first, in the order of their table; only what is used here has its real form.</summary>
    [ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView2
    {
        void GetCurrentViewMode(); void SetCurrentViewMode(); void GetFolder();
        void Item(int index, out nint id);
        void ItemCount(uint flags, out int count);
        void Items(); void GetSelectionMarkedItem(); void GetFocusedItem();
        [PreserveSig] int GetItemPosition(nint id, out Point at);
        void GetSpacing(); void GetDefaultSpacing();
        [PreserveSig] int GetAutoArrange();
        void SelectItem();
        [PreserveSig] int SelectAndPositionItems(uint count, [MarshalAs(UnmanagedType.LPArray)] nint[] ids, [MarshalAs(UnmanagedType.LPArray)] Point[] to, uint flags);
        void SetGroupBy(); void GetGroupBy(); void SetViewProperty(); void GetViewProperty(); void SetTileViewProperties(); void SetExtendedTileViewProperties();
        void SetText(); void SetCurrentFolderFlags(); void GetCurrentFolderFlags(); void GetSortColumnCount(); void SetSortColumns(); void GetSortColumns();
        [PreserveSig] int GetItem(int index, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(); void GetParent();
        [PreserveSig] int GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
}
