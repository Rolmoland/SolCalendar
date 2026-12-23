using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Application = System.Windows.Application;

namespace Calendar;

internal sealed class Program : Application
{
    private readonly Board board;
    private readonly CalendarStore store;
    private readonly DispatcherTimer settingsDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly Forms.NotifyIcon tray = new();
    private readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer iconDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly Desktop.EventCallback callback;
    private nint hook, parent, list;
    private HwndSource? host;
    private List<Rectangle> icons = [];
    private Rectangle area, original, preferred;
    private string? monitor;
    private Point start;
    private bool resizing;
    private DateTime today = DateTime.Today;

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, @"Local\Calendar.Desktop.Editor", out bool first);
        if (!first) return;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject.ToString()!);
        System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "Calendar.db");
        try
        {
            using var database = new CalendarStore(path);
            new Program(database).Run();
        }
        catch (Exception error)
        {
            Forms.MessageBox.Show($"日历运行失败。\n{path}\n{error.Message}", "桌面日历", Forms.MessageBoxButtons.OK, Forms.MessageBoxIcon.Error);
        }
    }

    internal static bool TryWrite(Action action)
    {
        try { action(); return true; }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Forms.MessageBox.Show($"本次修改未保存，请检查数据目录权限和剩余空间后重试。\n{error.Message}",
                "桌面日历", Forms.MessageBoxButtons.OK, Forms.MessageBoxIcon.Warning);
            return false;
        }
    }

    private static void Log(string message) => File.AppendAllText(Path.Combine(Path.GetTempPath(), "Calendar-phase1.log"),
        $"{DateTime.Now:O} {message}\n");

    private Program(CalendarStore database)
    {
        store = database;
        var settings = store.ReadSettings();
        board = new Board(store, settings);
        preferred = settings.Bounds;
        monitor = settings.Monitor;
        board.SettingsChanged += ScheduleSettings;
        settingsDelay.Tick += (_, _) => SaveSettings();
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        tray.Icon = SystemIcons.Application;
        tray.Text = "桌面日历";
        tray.MouseUp += (_, e) =>
        {
            if (e.Button != Forms.MouseButtons.Right) return;
            var menu = new System.Windows.Controls.ContextMenu();
            void Add(string title, Action command)
            {
                var item = new System.Windows.Controls.MenuItem { Header = title };
                item.Click += (_, _) => command();
                menu.Items.Add(item);
            }
            Add("回到今天", () => board.ShowMonth(DateTime.Today));
            Add(board.Locked ? "解锁位置" : "锁定位置", () => board.SetLocked(!board.Locked));
            Add("恢复默认位置", () => { ResetPosition(); Place(); ScheduleSettings(); });
            Add("重新挂接桌面", Attach);
            Add("退出日历", () => { if (board.CommitEditor() && SaveSettings()) Shutdown(); });
            menu.IsOpen = true;
        };
        tray.Visible = true;
        tray.DoubleClick += (_, _) => board.ShowMonth(DateTime.Today);
        board.DragStarted += resize => { resizing = resize; start = Forms.Cursor.Position; original = area; };
        board.DragMoved += Drag;
        callback = OnIconEvent;
        iconDelay.Tick += (_, _) => { iconDelay.Stop(); RefreshIcons(); };
        watch.Tick += (_, _) =>
        {
            if (host == null || host.IsDisposed || !Desktop.IsWindow(parent) || !Desktop.IsWindow(list)) Attach();
            if (today != DateTime.Today)
            {
                today = DateTime.Today;
                board.RefreshDate();
            }
        };
        SystemEvents.DisplaySettingsChanged += ScreensChanged;
        Startup += (_, _) => { Attach(); watch.Start(); };
        SessionEnding += (_, e) => e.Cancel = !board.CommitEditor() || !SaveSettings();
        Exit += (_, _) =>
        {
            SystemEvents.DisplaySettingsChanged -= ScreensChanged;
            if (hook != 0) Desktop.UnhookWinEvent(hook);
            tray.Dispose();
            host?.Dispose();
        };
    }

    private void ScheduleSettings()
    {
        settingsDelay.Stop();
        settingsDelay.Start();
    }

    private bool SaveSettings()
    {
        settingsDelay.Stop();
        return TryWrite(() => store.WriteSettings(new(board.TransparencyPercent, board.Locked, monitor, preferred)));
    }

    private void Attach()
    {
        var shell = Desktop.Find();
        if (shell.Parent == 0 || shell.Icons == 0) return;
        (parent, list) = shell;
        if (host is { IsDisposed: false })
        {
            host.RootVisual = null;
            host.Dispose();
        }
        ReadIcons();
        if (preferred.IsEmpty) ResetPosition();
        else if (area.IsEmpty) RestorePosition();
        var options = new HwndSourceParameters("Calendar.Phase1", area.Width, area.Height)
        {
            ParentWindow = parent, WindowStyle = 0x44000000, // WS_CHILD | WS_CLIPSIBLINGS
            UsesPerPixelTransparency = true
        };
        host = new HwndSource(options) { RootVisual = board };
        host.AddHook(HandleMessage);
        if (hook != 0) Desktop.UnhookWinEvent(hook);
        hook = Desktop.SetWinEventHook(0x8000, 0x800B, 0, callback, 0, 0, 2);
        Place();
        Log($"host={host.Handle} parent={parent} list={list} icons={icons.Count} area={area}");
    }

    private nint HandleMessage(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg is 0x0201 or 0x0203) Desktop.SetFocus(hwnd);
        return 0;
    }

    private void OnIconEvent(nint h, uint kind, nint window, int obj, int child, uint thread, uint time)
    {
        if (window == list && (kind <= 0x8004 || kind == 0x800B)) iconDelay.Start();
    }

    private void ReadIcons()
    {
        try { icons = Desktop.ReadIcons(list); }
        catch (COMException e) { Log(e.Message); }
    }

    private void RefreshIcons()
    {
        ReadIcons();
        Place();
    }

    private void ResetPosition()
    {
        var screen = Forms.Screen.PrimaryScreen!;
        var work = screen.WorkingArea;
        int right = work.Right - work.Width / 40;
        int left = right - (int)(work.Width * 0.61);
        int occupied = icons.Where(i => work.IntersectsWith(i) && i.Right <= work.Left + work.Width / 2)
            .Select(i => i.Right).DefaultIfEmpty(work.Left).Max();
        left = Math.Max(left, occupied + 18);
        int height = (int)(work.Height * 0.78);
        area = preferred = Fit(new Rectangle(left, work.Top + (work.Height - height) / 2, right - left, height), work);
        monitor = screen.DeviceName;
    }

    private void RestorePosition()
    {
        var target = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == monitor);
        area = Fit(preferred, (target ?? Forms.Screen.PrimaryScreen!).WorkingArea);
    }

    private void ScreensChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        RestorePosition();
        RefreshIcons();
    });

    private Rectangle Fit(Rectangle rect, Rectangle work)
    {
        double scale = Desktop.GetDpiForWindow(host?.Handle ?? parent) / 96d;
        rect.Width = Math.Min(work.Width, Math.Max(rect.Width, (int)(650 * scale)));
        rect.Height = Math.Min(work.Height, Math.Max(rect.Height, (int)(480 * scale)));
        rect.X = Math.Clamp(rect.X, work.Left, work.Right - rect.Width);
        rect.Y = Math.Clamp(rect.Y, work.Top, work.Bottom - rect.Height);
        return rect;
    }

    private void Drag()
    {
        var cursor = Forms.Cursor.Position;
        var next = original;
        int dx = cursor.X - start.X, dy = cursor.Y - start.Y;
        if (resizing) { next.Width += dx; next.Height += dy; }
        else next.Offset(dx, dy);
        var screen = Forms.Screen.FromPoint(resizing ? original.Location : cursor);
        monitor = screen.DeviceName;
        area = preferred = Fit(next, screen.WorkingArea);
        Place();
        ScheduleSettings();
    }

    private void Place()
    {
        if (host is { IsDisposed: false }) Desktop.Place(host.Handle, parent, area, icons);
    }
}
