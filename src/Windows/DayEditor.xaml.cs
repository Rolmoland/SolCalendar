using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Calendar;

internal enum Tool { Text, Ink, Paper, Repeat, Delete }

public partial class DayEditor : Window
{
    private readonly Day original;
    private readonly DateTime date;
    private readonly Planner planner;
    private readonly List<(Day Draft, int Line)> history = [];
    private readonly Guid? placeholder;
    private Day draft;
    private bool updating, closing, prompting;
    private Paragraph[] Rows => Input.Document.Blocks.OfType<Paragraph>().ToArray();
    private int Current => Math.Max(0, Array.IndexOf(Rows, Input.CaretPosition.Paragraph));
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0, 119, 92));

    internal DayEditor(Planner planner, DateTime date, int index, Tool tool)
    {
        InitializeComponent();
        this.planner = planner;
        this.date = date;
        original = draft = planner.Read(date);
        Heading.Text = date.ToString("yyyy年M月d日  dddd", CultureInfo.GetCultureInfo("zh-CN"));
        if (index < 0 || index >= draft.Lines.Length)
        {
            var blank = new Entry("");
            placeholder = blank.Id;
            index = draft.Lines.Length;
            draft = draft with { Lines = [..draft.Lines, blank] };
        }
        Render(index);
        Input.TextChanged += Changed;
        Input.SelectionChanged += (_, _) => { if (!updating) UpdateTools(); };
        Input.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => QueueRepeatMarkers()));
        DataObject.AddPastingHandler(Input, (_, e) =>
        {
            if (e.DataObject.GetDataPresent(DataFormats.UnicodeText)) e.FormatToApply = DataFormats.UnicodeText;
            else e.CancelCommand();
        });
        Input.PreviewMouseDown += (_, _) => Options.Visibility = Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            Activate();
            Input.Focus();
            FocusLine(index);
            if (tool == Tool.Paper) ChoosePaper();
            if (tool == Tool.Ink) ChooseInk();
            if (tool == Tool.Repeat) ChooseRepeat();
            if (tool == Tool.Delete) Delete();
        };
        Deactivated += (_, _) =>
        {
            if (!closing && !prompting) Dispatcher.InvokeAsync(() => { if (!IsActive && IsVisible) Commit(); });
        };
        Closing += (_, e) => { if (!closing) e.Cancel = !TrySave(); };
    }

    internal void OpenNear(FrameworkElement anchor)
    {
        var point = anchor.PointToScreen(new Point(0, 0));
        var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)point.X, (int)point.Y)).WorkingArea;
        var scale = VisualTreeHelper.GetDpi(anchor).DpiScaleX;
        int width = Math.Min(work.Width, (int)(Width * scale));
        int height = Math.Min(work.Height, (int)(Height * scale));
        int x = Math.Clamp((int)point.X, work.Left, work.Right - width);
        int y = Math.Clamp((int)point.Y, work.Top, work.Bottom - height);
        SourceInitialized += (_, _) => Desktop.PositionEditor(new WindowInteropHelper(this).Handle, x, y, width, height);
        Show();
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e) => DragMove();
    private void Save(object sender, RoutedEventArgs e) => Commit();
    internal bool Commit()
    {
        if (closing) return true;
        if (prompting || !TrySave()) return false;
        Close();
        return true;
    }

    private bool TrySave()
    {
        var lines = draft.Lines.ToList();
        if (lines.Count > 0 && lines[^1].Id == placeholder && lines[^1].Blank)
            lines.RemoveAt(lines.Count - 1);
        var scopes = new Dictionary<Guid, Scope>();
        foreach (var row in original.Lines.Where(r => r.Repeat != Repeat.None))
        {
            var changed = lines.FirstOrDefault(x => x.Id == row.Id && !x.Blank);
            if (changed != null && changed with { Done = row.Done } == row) continue;
            prompting = true;
            var scope = PickScope(row, changed == null, changed?.Repeat != row.Repeat || changed.Plan != row.Plan);
            prompting = false;
            if (scope == null) { Activate(); Input.Focus(); return false; }
            scopes[row.Id] = scope.Value;
        }
        var saved = draft with { Lines = lines.Select(x => x.Blank ? new Entry("") { Id = x.Id } : x).ToArray() };
        prompting = true;
        bool success = Program.TryWrite(() => planner.Save(date, saved, scopes));
        prompting = false;
        if (!success) { Activate(); Input.Focus(); return false; }
        closing = true;
        return true;
    }

    private Scope? PickScope(Entry row, bool deleting, bool frequencyChanged)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        var dialog = new Window { Owner = this, Title = deleting ? "删除重复任务" : "修改重复任务",
            Content = panel, SizeToContent = SizeToContent.Height, Width = 282, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        panel.Children.Add(new TextBlock { Text = row.Title, TextTrimming = TextTrimming.CharacterEllipsis });
        Scope? result = null;
        var choices = new List<(string, Scope)> { ("仅当天", Scope.One), ("当天及之后", Scope.Future), ("整个重复周期", Scope.All) };
        if (deleting)
        {
            if (date == DateTime.Today) choices.RemoveAt(1);
            choices.Insert(0, ("从今天起停止重复（推荐）", Scope.StopToday));
        }
        foreach (var (label, scope) in choices)
        {
            var button = new Button { Content = label, Height = 32, Margin = new Thickness(0, 7, 0, 0),
                IsDefault = scope == (deleting ? Scope.StopToday : Scope.Future) };
            button.Click += (_, _) =>
            {
                if (deleting && scope == Scope.All && MessageBox.Show(dialog, "将同时删除历史打卡记录，确定删除整个周期？",
                    "删除重复任务", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                if (!deleting && frequencyChanged && scope == Scope.All && MessageBox.Show(dialog,
                    "将重新计算整个周期，不再匹配的历史打卡会被移除。继续吗？", "修改重复规则",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                result = scope;
                dialog.Close();
            };
            panel.Children.Add(button);
        }
        dialog.ShowDialog();
        return result;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (e.Key == Key.Escape) { closing = true; Close(); }
        else if (ctrl && e.Key == Key.Enter) Commit();
        else if (ctrl && e.Key == Key.Z) Undo();
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Shift) EditingCommands.EnterParagraphBreak.Execute(null, Input);
        else if (ctrl && e.Key is Key.B or Key.I or Key.U) { /* Only whole-row styles are supported. */ }
        else return;
        e.Handled = true;
    }

    private void Remember(int index)
    {
        history.Add((draft, index));
        if (history.Count > 100) history.RemoveAt(0);
    }

    private void Changed(object sender, TextChangedEventArgs e)
    {
        if (updating) return;
        var rows = Rows;
        if (rows.Length == 0)
        {
            Remember(0);
            draft = draft with { Lines = [new Entry("")] };
            Dispatcher.InvokeAsync(() => { if (IsVisible && Rows.Length == 0) Render(0); });
            return;
        }
        var titles = rows.Select(p => new TextRange(p.ContentStart, p.ContentEnd).Text).ToArray();
        var before = draft.Lines;
        if (titles.SequenceEqual(before.Select(x => x.Title))) return;
        // Match untouched suffixes as well as prefixes so inserting a line keeps the next task's ID.
        int prefix = 0, suffix = 0, common = Math.Min(before.Length, titles.Length);
        while (prefix < common && titles[prefix] == before[prefix].Title) prefix++;
        // A multiline insertion into the add row can itself end with a blank line.
        bool fillingPlaceholder = prefix == before.Length - 1 && before[^1].Id == placeholder && before[^1].Blank;
        if (!fillingPlaceholder)
        {
            while (suffix < common - prefix && titles[^(suffix+1)] == before[^(suffix+1)].Title) suffix++;
        }
        var lines = new Entry[titles.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            int source = i >= lines.Length - suffix ? before.Length - (lines.Length - i) : i;
            lines[i] = i < lines.Length - suffix && i >= before.Length - suffix
                ? new Entry(titles[i]) : before[source] with { Title = titles[i] };
        }
        Remember(Math.Min(prefix, before.Length - 1));
        draft = draft with { Lines = lines };
        Paint(rows);
    }

    private void Render(int index)
    {
        updating = true;
        Input.Document.Blocks.Clear();
        foreach (var line in draft.Lines) Input.Document.Blocks.Add(new Paragraph(new Run(line.Title)));
        FocusLine(index);
        Paint(Rows);
    }

    private void FocusLine(int index)
    {
        var row = Rows[Math.Clamp(index, 0, Rows.Length - 1)];
        Input.CaretPosition = row.ContentEnd;
        if (IsLoaded) { Input.Focus(); row.BringIntoView(); }
    }

    private void Paint(Paragraph[] rows)
    {
        updating = true;
        for (int i = 0; i < rows.Length; i++)
        {
            var item = draft.Lines[i];
            rows[i].Foreground = item.Foreground(true);
            rows[i].TextDecorations = item.Done ? TextDecorations.Strikethrough : null;
        }
        Heading.Foreground = draft.Background is Color bg ? new SolidColorBrush(bg) : Brushes.Black;
        updating = false;
        UpdateTools();
        RepeatMarkers.Visibility = draft.Lines.Any(x => !x.Blank && x.Repeat != Repeat.None)
            ? Visibility.Visible : Visibility.Collapsed;
        QueueRepeatMarkers();
    }

    private int[] Selected()
    {
        var rows = Rows;
        var selection = Input.Selection;
        int first = Math.Max(0, Array.IndexOf(rows, selection.Start.Paragraph));
        int last = Math.Max(first, Array.IndexOf(rows, selection.End.Paragraph));
        if (!selection.IsEmpty && selection.End.Paragraph == null) last = rows.Length - 1;
        if (last > first && new TextRange(rows[last].ContentStart, selection.End).Text.Length == 0) last--;
        return Enumerable.Range(first, last - first + 1).Where(i => i < draft.Lines.Length && !draft.Lines[i].Blank).ToArray();
    }

    private void UpdateTools()
    {
        if (Current >= draft.Lines.Length) return;
        var task = draft.Lines[Current];
        var selected = Selected();
        Strike.IsEnabled = Ink.IsEnabled = selected.Length > 0;
        Strike.ToolTip = selected.Length > 0 && selected.All(i => draft.Lines[i].Done) ? "取消完成" : "标记完成";
        InkSample.Background = task.Ink is Color c ? new SolidColorBrush(c) : Brushes.Black;
        Loop.IsEnabled = !task.Blank;
        Loop.Foreground = task.Repeat == Repeat.None ? Brushes.DimGray : Accent;
        Back.IsEnabled = history.Count > 0;
    }

    private void Modify(int[] indices, Func<Entry, Entry> change)
    {
        var lines = draft.Lines.ToArray();
        foreach (int i in indices) lines[i] = change(lines[i]);
        if (!lines.SequenceEqual(draft.Lines))
        {
            Remember(Current);
            draft = draft with { Lines = lines };
            Paint(Rows);
        }
        Options.Visibility = Visibility.Collapsed;
        Input.Focus();
    }

    private void Toggle(object sender, RoutedEventArgs e)
    {
        var selected = Selected();
        bool done = selected.Any(i => !draft.Lines[i].Done);
        Modify(selected, x => x with { Done = done });
    }

    private void Undo(object? sender = null, RoutedEventArgs? e = null)
    {
        if (history.Count == 0) return;
        var state = history[^1];
        history.RemoveAt(history.Count - 1);
        draft = state.Draft;
        Options.Visibility = Visibility.Collapsed;
        Render(state.Line);
    }

    private void Delete(object? sender = null, RoutedEventArgs? e = null)
    {
        int index = Current;
        Remember(index);
        var lines = draft.Lines.ToList();
        lines.RemoveAt(index);
        if (lines.Count == 0) lines.Add(new Entry(""));
        draft = draft with { Lines = lines.ToArray() };
        Options.Visibility = Visibility.Collapsed;
        Render(index);
    }

    private UniformGrid Choices(string name, int columns)
    {
        var panel = new UniformGrid { Columns = columns, Margin = new Thickness(3, 5, 3, 5) };
        bool hide = Options.Visibility == Visibility.Visible && Equals(Options.Tag, name);
        Options.Children.Clear();
        Options.Children.Add(panel);
        Options.Tag = name;
        Options.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        return panel;
    }

    private void ChooseInk(object? sender = null, RoutedEventArgs? e = null) => Palette(false);
    private void ChoosePaper(object? sender = null, RoutedEventArgs? e = null) => Palette(true);
    private void Palette(bool paper)
    {
        var selected = Selected();
        var panel = Choices(paper ? "paper" : "ink", 8);
        string[] names = ["恢复默认", "红色", "橙色", "金色", "绿色", "蓝色", "紫色", "粉色"];
        string[] colors = ["", "#E05954", "#DC732B", "#B9911A", "#15996F", "#4289DD", "#9970DB", "#DD5894"];
        for (int i = 0; i < names.Length; i++)
        {
            Color? color = i == 0 ? null : (Color)ColorConverter.ConvertFromString(colors[i]);
            var button = new Button { ToolTip = names[i], Width = 32, Content = color == null ? "\uE711" :
                new Ellipse { Fill = new SolidColorBrush(color.Value), Width = 19, Height = 19 } };
            button.Click += (_, _) =>
            {
                if (!paper) { Modify(selected, x => x with { Ink = color }); return; }
                Remember(Current);
                draft = draft with { Background = color };
                Options.Visibility = Visibility.Collapsed;
                Paint(Rows);
                Input.Focus();
            };
            panel.Children.Add(button);
        }
    }

    private void ChooseRepeat(object? sender = null, RoutedEventArgs? e = null)
    {
        int index = Current;
        var task = draft.Lines[index];
        if (task.Blank) return;
        Options.Visibility = Visibility.Collapsed;
        prompting = true;
        try
        {
            var dialog = new RepeatDialog(task, date, planner.AnchorFor(task, date)) { Owner = this };
            if (dialog.ShowDialog() == true) Modify([index], _ => dialog.Result);
        }
        finally { prompting = false; Input.Focus(); }
    }

    private void QueueRepeatMarkers()
    {
        if (RepeatMarkers.Visibility != Visibility.Visible) return;
        Dispatcher.InvokeAsync(() =>
        {
            RepeatMarkers.Children.Clear();
            var rows = Rows;
            for (int index = 0; index < rows.Length; index++)
            {
                var task = draft.Lines[index];
                if (task.Blank || task.Repeat == Repeat.None) continue;
                var rect = rows[index].ContentStart.GetCharacterRect(LogicalDirection.Forward);
                if (rect.IsEmpty || rect.Bottom < 0 || rect.Y > Input.ActualHeight) continue;
                var marker = new TextBlock { Text = "\uE8EE", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    Foreground = Brushes.SlateGray, FontSize = 11 };
                Canvas.SetLeft(marker, 5);
                Canvas.SetTop(marker, rect.Y + (rect.Height - 11) / 2);
                RepeatMarkers.Children.Add(marker);
            }
        }, DispatcherPriority.Loaded);
    }
}
