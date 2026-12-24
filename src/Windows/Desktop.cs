using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using Accessibility;

namespace Calendar;

internal static class Desktop
{
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string name, string? title = null);
    [DllImport("user32")] private static extern bool ScreenToClient(nint hwnd, ref Point p);
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    internal static Rectangle Bounds(nint hwnd, Rectangle fallback) =>
        GetWindowRect(hwnd, out var r) && r.Right > r.Left && r.Bottom > r.Top
            ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : fallback;
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
    [DllImport("user32")] private static extern int SetWindowRgn(nint h, nint region, bool redraw);
    [DllImport("gdi32")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32")] private static extern int CombineRgn(nint dest, nint a, nint b, int mode);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
    [DllImport("oleacc")] private static extern int AccessibleObjectFromWindow(nint hwnd, uint id, ref Guid type,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);
    [DllImport("user32")] internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32")] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32")] internal static extern nint SetFocus(nint hwnd);
    internal delegate void EventCallback(nint hook, uint type, nint hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32")] internal static extern nint SetWinEventHook(uint min, uint max, nint module,
        EventCallback callback, uint process, uint thread, uint flags);
    [DllImport("user32")] internal static extern bool UnhookWinEvent(nint hook);

    internal static (nint Parent, nint Icons) Find()
    {
        foreach (var name in new[] { "Progman", "WorkerW" })
        {
            nint parent = 0;
            while ((parent = FindWindowEx(0, parent, name)) != 0)
            {
                var view = FindWindowEx(parent, 0, "SHELLDLL_DefView");
                if (view != 0) return (view, FindWindowEx(view, 0, "SysListView32"));
            }
        }
        return default;
    }

    internal static List<Rectangle> ReadIcons(nint list)
    {
        var bounds = new List<Rectangle>();
        if (!IsWindowVisible(list)) return bounds;
        var iid = typeof(IAccessible).GUID;
        // OBJID_CLIENT exposes the desktop list's screen rectangles without icon names.
        Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(list, 0xFFFFFFFC, ref iid, out var items));
        try
        {
            int count = items.accChildCount;
            for (int i = 1; i <= count; i++)
            {
                try
                {
                    items.accLocation(out int x, out int y, out int w, out int h, i);
                    if (w > 0 && h > 0 && w < 700 && h < 700) bounds.Add(new Rectangle(x, y, w, h));
                }
                catch (ArgumentException) { /* The list header is not an icon. */ }
            }
        }
        finally { Marshal.ReleaseComObject(items); }
        return bounds;
    }

    internal static void PositionEditor(nint hwnd, int x, int y, int width, int height) =>
        SetWindowPos(hwnd, 0, x, y, width, height, 0x14);

    internal static void Place(nint hwnd, nint parent, Rectangle area, List<Rectangle> icons, bool moveOnly = false)
    {
        var point = area.Location;
        ScreenToClient(parent, ref point);
        const uint showWithoutActivation = 0x50, noSize = 0x01;
        SetWindowPos(hwnd, 0, point.X, point.Y, area.Width, area.Height, showWithoutActivation | (moveOnly ? noSize : 0));
        if (!icons.Exists(area.IntersectsWith))
        {
            SetWindowRgn(hwnd, 0, true);
            return;
        }
        var region = CreateRectRgn(0, 0, area.Width, area.Height);
        foreach (var icon in icons)
        {
            if (!area.IntersectsWith(icon)) continue;
            var hole = CreateRectRgn(icon.Left - area.X, icon.Top - area.Y, icon.Right - area.X, icon.Bottom - area.Y);
            CombineRgn(region, region, hole, 4); // RGN_DIFF: Explorer retains the icon's hit area.
            DeleteObject(hole);
        }
        if (SetWindowRgn(hwnd, region, true) == 0) DeleteObject(region);
    }
}
