using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Calendar;

public partial class Board : UserControl
{
    private readonly Planner planner;
    private DateTime month, first;
    private DayEditor? editor;
    private (DateTime Date, int Index)? selected;
    private (Entry Entry, bool Cut)? clipboard;
    private Point? dragStart;
    private static readonly Brush Mint = new SolidColorBrush(Color.FromRgb(133, 234, 202));
    private static readonly Brush Line = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
    internal bool Locked { get; private set; }
    internal event Action<bool>? DragStarted;
    internal event Action? DragMoved;
    internal event Action? SettingsChanged;
    internal event Action? SettingsRequested;
    internal Appearance Look { get; private set; } = new();
    private bool applying;
    internal int TransparencyPercent => (int)Transparency.Value;

    internal Board(CalendarStore store, DesktopSettings settings)
    {
        planner = new Planner(store);
        InitializeComponent();
        SetLocked(settings.Locked);
        Transparency.ValueChanged += (_, _) => { ApplyTransparency(); if (!applying) SettingsChanged?.Invoke(); };
        WireDrag(Header, false);
        WireDrag(Grip, true);
        PreviewMouseDown += (_, _) => { if (!Transparency.IsMouseOver) Focus(); };
        PreviewKeyDown += OnKey;
        PreviewMouseWheel += (_, e) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
            e.Handled = true;
            first = first.AddDays(-7 * Math.Sign(e.Delta));
            month = first.AddDays(20);
            Draw();
        };
        ApplyLook(settings.Style, settings.Transparency);
    }

    private void OpenSettings(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    internal void ApplyLook(Appearance look, int transparency)
    {
        applying = true;
        bool realign = Look.Sunday != look.Sunday;
        bool redraw = Look with { Fade = look.Fade, Background = look.Background } != look;
        Look = look;
        Transparency.Value = transparency;
        ApplyTransparency();
        applying = false;
        if (month == default) ShowMonth(DateTime.Today);
        else if (realign) ShowMonth(month);
        else if (redraw) Draw();
    }

    private void ApplyTransparency()
    {
        // A zero-alpha pixel in a layered HWND passes mouse clicks through to Explorer.
        byte alpha = (byte)Math.Max(1, Math.Round(255 * (100 - TransparencyPercent) / 100.0));
        var bg = Look.Background ?? Color.FromRgb(27, 36, 39);
        Surface.Opacity = 1 - Look.Fade / 100d;
        bg.A = Math.Max(alpha, (byte)Math.Ceiling(1 / Surface.Opacity));
        Surface.Background = new SolidColorBrush(bg);
        Percent.Text = $"{TransparencyPercent}%";
    }

    private void WireDrag(FrameworkElement element, bool resize)
    {
        element.MouseLeftButtonDown += (_, e) =>
        {
            if (Locked || Transparency.IsMouseOver) return;
            // CaptureMouse can dispatch a synchronous move before it returns.
            DragStarted?.Invoke(resize);
            element.CaptureMouse();
            e.Handled = true;
        };
        element.MouseMove += (_, _) => { if (element.IsMouseCaptured) DragMoved?.Invoke(); };
        element.MouseLeftButtonUp += (_, _) => element.ReleaseMouseCapture();
    }

    internal void SetLocked(bool value)
    {
        Locked = value;
        LockButton.Content = value ? "\uE72E" : "\uE785";
        LockButton.ToolTip = value ? "解锁位置与大小" : "锁定位置与大小";
        Header.Cursor = value ? Cursors.Arrow : Cursors.SizeAll;
        Grip.Visibility = value ? Visibility.Hidden : Visibility.Visible;
        SettingsChanged?.Invoke();
    }

    private void ToggleLock(object sender, RoutedEventArgs e) => SetLocked(!Locked);
    private void Previous(object sender, RoutedEventArgs e) => ShowMonth(month.AddMonths(-1));
    private void Next(object sender, RoutedEventArgs e) => ShowMonth(month.AddMonths(1));
    private void Today(object sender, RoutedEventArgs e) => ShowMonth(DateTime.Today);

    internal void ShowMonth(DateTime date)
    {
        month = new DateTime(date.Year, date.Month, 1);
        first = month.AddDays(-((int)month.DayOfWeek + (Look.Sunday ? 0 : 6)) % 7);
        Draw();
    }

    internal void RefreshDate() => Draw();

    private void Draw()
    {
        selected = null;
        Foreground = Look.Text is Color text ? new SolidColorBrush(text) : Brushes.White;
        Brush grid = Look.Grid is Color line ? new SolidColorBrush(line) : Line;
        Surface.BorderBrush = grid;
        Weekdays.Children.Clear();
        foreach (char day in Look.Sunday ? "日一二三四五六" : "一二三四五六日")
            Weekdays.Children.Add(new TextBlock { Text = "周" + day, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Center });
        Title.Text = month.ToString("yyyy年 M月");
        Days.Children.Clear();
        for (int i = 0; i < 42; i++)
        {
            DateTime date = first.AddDays(i);
            bool today = date == DateTime.Today;
            var content = new DockPanel();
            var number = new TextBlock { Text = date.Day.ToString(), FontSize = Look.DateSize,
                Foreground = today ? Mint : Foreground, Opacity = today || date.Month == month.Month ? 1 : 0.62,
                FontWeight = today ? FontWeights.Bold : FontWeights.Normal, Margin = new Thickness(6, 2, 0, 2) };
            if (today && Look.DateSize <= 20) number.Text += " 今天";
            DockPanel.SetDock(number, Dock.Top);
            content.Children.Add(number);
            var day = planner.Read(date);
            var list = new StackPanel();
            if (day.Lines.Length > 0)
                content.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            else content.Children.Add(list);
            var cell = new Border { Child = content, BorderBrush = today ? Mint : grid,
                BorderThickness = today ? new Thickness(1) : new Thickness(0, 1, 1, 0),
                Background = day.Background is Color color ? new SolidColorBrush(color) { Opacity = 0.46 }
                    : today ? new SolidColorBrush(Color.FromArgb(29, 89, 228, 185)) : Brushes.Transparent };
            for (int index = 0; index < day.Lines.Length; index++)
            {
                var task = day.Lines[index];
                list.Children.Add(new TextBlock { Tag = index, Text = (task.Repeat == Repeat.None ? "" : "↻ ") + task.Title,
                    ToolTip = task.Blank ? null : task.Title, FontSize = Look.TaskSize, MinHeight = Look.TaskSize + 6, Margin = new Thickness(6, 0, 3, Look.Spacing),
                    Foreground = task.Done || task.Ink != null ? task.Foreground(false) : Foreground, TextDecorations = task.Done ? TextDecorations.Strikethrough : null,
                    TextTrimming = TextTrimming.CharacterEllipsis, Background = Brushes.Transparent });
            }
            WireCell(cell, date, list);
            Days.Children.Add(cell);
        }
        var tasks = planner.Read(DateTime.Today).Lines.Where(x => !x.Blank).ToArray();
        Progress.Text = $"今日完成  {tasks.Count(x => x.Done)} / {tasks.Length}";
        Progress.ToolTip = Progress.Text;
    }

    private void WireCell(Border cell, DateTime date, StackPanel list)
    {
        int IndexAt(Point position)
        {
            for (int i = 0; i < list.Children.Count; i++)
            {
                var row = (TextBlock)list.Children[i];
                if (position.Y >= row.TranslatePoint(new Point(), list).Y &&
                    position.Y < row.TranslatePoint(new Point(0, row.RenderSize.Height + 2), list).Y) return (int)row.Tag;
            }
            return -1;
        }
        cell.PreviewMouseLeftButtonDown += (_, e) =>
        {
            int index = IndexAt(e.GetPosition(list));
            selected = (date, index);
            dragStart = index >= 0 && !string.IsNullOrWhiteSpace(((TextBlock)list.Children[index]).Text) ? e.GetPosition(this) : null;
            if (e.ClickCount != 2) return;
            e.Handled = true;
            dragStart = null;
            Open(cell, date, index);
        };
        cell.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragStart is not Point start || selected is not { } origin) return;
            if ((start - e.GetPosition(this)).Length < 6) return;
            dragStart = null;
            DragDrop.DoDragDrop(cell, origin, DragDropEffects.Move);
        };
        cell.AllowDrop = true;
        cell.Drop += (_, e) =>
        {
            if (e.Data.GetData(typeof((DateTime, int))) is not ValueTuple<DateTime, int> source) return;
            int position = DropPosition(list, e.GetPosition(list).Y, source.Item1 == date ? source.Item2 : -1);
            if (source.Item1 == date && position == source.Item2) return;
            if (!Program.TryWrite(() => planner.Move(source.Item1, source.Item2, date, position))) return;
            Draw();
        };
        cell.PreviewMouseRightButtonDown += (_, e) =>
        {
            e.Handled = true;
            int index = IndexAt(e.GetPosition(list));
            selected = (date, index);
            var menu = new ContextMenu();
            void Add(string name, Action action, bool enabled = true)
            {
                var item = new MenuItem { Header = name, IsEnabled = enabled };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }
            Add(index < 0 ? "新增任务" : "编辑", () => Open(cell, date, index));
            if (index >= 0)
            {
                Add("设置重复", () => Open(cell, date, index, Tool.Repeat));
                var move = new MenuItem { Header = "移动到日期" };
                var picker = new System.Windows.Controls.Calendar { DisplayDate = date };
                picker.SelectedDatesChanged += (_, _) =>
                {
                    if (picker.SelectedDate is not DateTime target || target == date) return;
                    menu.IsOpen = false;
                    if (!Program.TryWrite(() => planner.Move(date, index, target, planner.Read(target).Lines.Length))) return;
                    Draw();
                };
                move.Items.Add(new MenuItem { Header = picker, StaysOpenOnClick = true });
                menu.Items.Add(move);
                Add("复制", () => Copy(date, index, false));
                Add("删除", () => Open(cell, date, index, Tool.Delete));
            }
            Add("粘贴", () => Paste(date), clipboard != null);
            Add("日期背景色", () => Open(cell, date, index, Tool.Paper));
            menu.IsOpen = true;
        };
    }

    internal static int DropPosition(StackPanel list, double y, int sourceIndex)
    {
        int position = 0;
        foreach (UIElement row in list.Children)
        {
            if (y < row.TranslatePoint(new Point(0, row.RenderSize.Height / 2), list).Y) break;
            position++;
        }
        return sourceIndex >= 0 && sourceIndex < position ? position - 1 : position;
    }

    private void Open(Border anchor, DateTime date, int index, Tool tool = Tool.Text)
    {
        if (!CommitEditor()) return;
        editor = new DayEditor(planner, date, index, tool);
        editor.Closed += (_, _) => { editor = null; Draw(); };
        editor.OpenNear(anchor);
    }

    internal bool CommitEditor() => editor?.Commit() ?? true;

    internal Backup Snapshot() => planner.Snapshot();

    internal void Migrate(Backup backup)
    {
        planner.Restore(backup, migration: true);
        clipboard = null;
        Draw();
    }

    internal void Restore(Backup backup)
    {
        planner.Restore(backup);
        clipboard = null;
        SetLocked(backup.Desktop.Locked);
        ApplyLook(backup.Desktop.Style, backup.Desktop.Transparency);
        Draw();
    }

    private void Copy(DateTime date, int index, bool cut)
    {
        var day = planner.Read(date);
        if (index < 0 || index >= day.Lines.Length || day.Lines[index].Blank) return;
        var task = day.Lines[index];
        if (cut)
        {
            var lines = day.Lines.ToList();
            lines.RemoveAt(index);
            if (!Program.TryWrite(() => planner.Save(date, day with { Lines = lines.ToArray() }, []))) return;
            Draw();
        }
        clipboard = (new Entry(task.Title, cut && task.Done, task.Ink), cut);
    }

    private void Paste(DateTime date)
    {
        if (clipboard is not { } copy) return;
        var day = planner.Read(date);
        if (!Program.TryWrite(() => planner.Save(date, day with { Lines = [..day.Lines, copy.Entry with { Id = Guid.NewGuid() }] }, []))) return;
        if (copy.Cut) clipboard = null;
        Draw();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        if (e.Key == Key.Z) Program.TryWrite(() => { if (planner.Undo()) Draw(); });
        else if (selected is not { } item) return;
        else if (e.Key == Key.V) Paste(item.Date);
        else if (e.Key is Key.C or Key.X) Copy(item.Date, item.Index, e.Key == Key.X);
        else return;
        e.Handled = true;
    }
}
