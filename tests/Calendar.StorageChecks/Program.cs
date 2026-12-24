using System.IO;
using System.Windows.Controls;
using System.Windows.Interop;
using Rectangle = System.Drawing.Rectangle;
using System.Windows.Media;
using Calendar;
using Microsoft.Data.Sqlite;

internal static class StorageChecks
{
    static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    [STAThread]
    static void Main(string[] args)
    {
        CheckMove();
        RecurrenceChecks.Run();
        CheckAppearance();
        CheckBlankLines();
        BackupChecks.Run();
        MigrationChecks.Run(args.FirstOrDefault());
        var path = Path.Combine(Path.GetTempPath(), $"calendar-check-{Guid.NewGuid():N}.db");
        var first = new DateTime(2026, 12, 31);
        var next = first.AddDays(1);
        var task = new Entry("中文 ' SQLite", true, Colors.Blue);
        var daily = new Entry("每日", false, Colors.Red, Repeat.Daily);
        var settings = new DesktopSettings(100, false, "test", new System.Drawing.Rectangle(-800, 0, 800, 600))
            { Style = new(18, 16, 5, true, 0, Colors.AliceBlue, Colors.Coral, Colors.Black) };
        try
        {
            using (var store = new CalendarStore(path))
            {
                var planner = new Planner(store);
                Check(planner.Read(DateTime.Today).Lines.Length == 0, "Unexpected sample tasks");
                planner.Save(first, new Day([task, new(""), daily, new("")], Colors.Pink), []);
                planner.Save(next, new Day([daily with { Done = true }]), []);
                planner.Move(next, 0, next.AddDays(1), 0);
                planner.Save(first.AddDays(-1), new Day([], Colors.Lime), []);
                store.WriteSettings(settings);
            }
            // Simulate an existing PC-3 preview database before reopening and editing tasks.
            using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "PRAGMA user_version=3";
                cmd.ExecuteNonQuery();
            }
            using (var store = new CalendarStore(path))
            {
                var planner = new Planner(store);
                Check(!planner.Undo(), "Undo history survived restart");
                var day = planner.Read(first);
                Check(day.Background == Colors.Pink && day.Lines is [var a, var b]
                    && a == task && b == daily, "Content, formatting or identity mismatch");
                Check(planner.Read(first.AddDays(-1)).Background == Colors.Lime, "Background lost");
                Check(planner.Read(next).Lines.Length == 0, "Skipped instance came back");
                var moved = planner.Read(next.AddDays(1)).Lines;
                Check(moved.Length == 2 && moved[0].SeriesId == daily.Id && moved[0].Done && moved[1] == daily, "Move lost");
                Check(planner.Read(next.AddDays(300)).Lines.Single() == daily, "Rule lost");
                Check(store.ReadSettings() == settings, "Settings mismatch");
                var board = new Board(store, settings);
                var slider = (Slider)board.FindName("Transparency");
                var surface = (Border)board.FindName("Surface");
                Check(((SolidColorBrush)surface.Background).Color.A == 1, "Transparent background failed");
                slider.Value = 0;
                Check(((SolidColorBrush)surface.Background).Color.A == 255 && surface.Opacity == 1, "Opaque background failed");
                try
                {
                    planner.Save(first, new Day([task, task]), []);
                    throw new Exception("Expected duplicate ID to fail");
                }
                catch (SqliteException e) when (e.SqliteErrorCode == 19) { }
                Check(planner.Read(first).Lines.SequenceEqual(day.Lines) && !planner.Undo(), "Failed write changed memory");
                using var second = new CalendarStore(path);
                var stale = new Planner(second);
                Check(stale.Read(first).Lines.SequenceEqual(day.Lines), "Failed write changed disk");
                planner.Move(first, 0, next, 0);
                Check(planner.Undo(), "Cannot undo move");
                try
                {
                    stale.Save(first, new Day([]), []);
                    throw new Exception("Stale write accepted");
                }
                catch (InvalidDataException) { }
            }
            using var final = new CalendarStore(path);
            var restored = new Planner(final);
            Check(restored.Read(first).Lines[0] == task && restored.Read(next).Lines.Length == 0, "Undo not persisted");
            Console.WriteLine("PASS: reopen, formatting, recurrence, moves, settings, transparency, rollback, undo and stale writes");
        }
        finally { File.Delete(path); }
    }

    private static void CheckBlankLines()
    {
        using var store = new CalendarStore(":memory:");
        var date = new DateTime(2026, 12, 24);
        var first = new Entry("第一条", true, Colors.Blue);
        var second = new Entry("第二条");
        var last = new Entry("第三条", Ink: Colors.Red);
        var before = store.Load();
        var legacy = before.Copy();
        legacy.Days[date] = new([first, second, new(""), new(""), last, new("")], Colors.Pink);
        legacy.Days[date.AddDays(1)] = new([new("　"), new("\t")]);
        store.Write(before, legacy);
        var planner = new Planner(store);
        var migrated = store.Load();
        Check(migrated.Days[date].Lines.SequenceEqual([first, second, last]) && migrated.Days[date].Background == Colors.Pink
            && !migrated.Days.ContainsKey(date.AddDays(1)) && !planner.Undo(), "Legacy blank cleanup failed");

        var editor = new DayEditor(planner, date, 2, Tool.Text);
        Check(editor.Input.Document.Blocks.Count == 3, "Legacy editor still contains blanks");
        editor.Input.AppendText("\r\n\r\n  \r\n第四条\r\n\r\n");
        Check(editor.Input.Document.Blocks.Count > 4, "Editing removed draft blanks too early");
        Check(editor.Commit(), "Editor commit failed");
        var saved = store.Load().Days[date].Lines;
        Check(saved.Length == 4 && saved.Take(3).SequenceEqual([first, second, last]) && saved[3].Title == "第四条", "Blank rows saved or attributes changed");
        var reopened = new DayEditor(new Planner(store), date, 3, Tool.Text);
        Check(reopened.Input.Document.Blocks.Count == 4 && reopened.Input.CaretPosition.Paragraph == reopened.Input.Document.Blocks.LastBlock,
            "Reopened editor contains gaps or targets wrong task");
        reopened.Close();
        var board = new Board(store, new());
        board.ShowMonth(date);
        var cell = (DockPanel)((Border)board.Days.Children[24]).Child;
        var list = (StackPanel)((ScrollViewer)cell.Children[1]).Content;
        Check(list.Children.Cast<TextBlock>().Select(x => x.Text).SequenceEqual(saved.Select(x => x.Title)), "Desktop has gaps");
        var empty = new DayEditor(planner, date.AddDays(1), -1, Tool.Text);
        empty.Input.AppendText(" \r\n　\r\n\t");
        empty.Commit();
        var fresh = new DayEditor(planner, date.AddDays(1), -1, Tool.Text);
        Check(fresh.Input.Document.Blocks.Count == 1 && !store.Load().Days.ContainsKey(date.AddDays(1)), "Whitespace-only day not empty");
        fresh.Close();
        Console.WriteLine("PASS: legacy cleanup, draft blanks, commit, reopen, desktop, caret and whitespace-only day");
    }

    private static void CheckMove()
    {
        using var parent = new HwndSource(new HwndSourceParameters("Hidden test", 1400, 900) { WindowStyle = 0 });
        using var child = new HwndSource(new HwndSourceParameters("SolCalendar", 1100, 700)
            { ParentWindow = parent.Handle, WindowStyle = 0x40000000 });
        var custom = new Rectangle(20, 30, 887, 593);
        Desktop.Place(child.Handle, parent.Handle, custom, []);
        Check(Desktop.Bounds(child.Handle, default) == custom, "Resize failed");
        var work = new Rectangle(0, 0, 1400, 900);
        var moved = Program.ClampPosition(new Rectangle(900, 600, custom.Width, custom.Height), work);
        Check(moved.Right == work.Right && moved.Bottom == work.Bottom && moved.Size == custom.Size, "Move changed size at edge");
        Desktop.Place(child.Handle, parent.Handle, new Rectangle(moved.Location, new System.Drawing.Size(1100, 700)), [], moveOnly: true);
        Check(Desktop.Bounds(child.Handle, default) == moved, "Native move restored stale size");
        Check(Program.ClampPosition(moved, new Rectangle(-800, 0, 800, 550)).Size == custom.Size, "Move resized on a second display");
        Console.WriteLine("PASS: custom window size survives native move and edge clamping");
    }

    private static void CheckAppearance()
    {
        using var store = new CalendarStore(":memory:");
        var date = new DateTime(2026, 2, 1);
        var initial = store.ReadSettings();
        new Planner(store).Save(date, new Day([new("普通"), new("高亮", false, Colors.Red), new("完成", true, Colors.Red)]), []);
        var board = new Board(store, initial);
        board.ShowMonth(date);
        int changes = 0;
        board.SettingsChanged += () => changes++;
        var dialog = new SettingsDialog(board, initial, false, (_, _) => throw new Exception("Unexpected save"));
        dialog.WeekStart.SelectedIndex = 1;
        dialog.DateSize.Value = 20;
        dialog.TaskSize.Value = 16;
        dialog.Spacing.Value = 8;
        dialog.Fade.Value = 40;
        dialog.Glass.Value = 100;
        Check(changes == 0 && board.Surface.Opacity == 0.6 && board.TransparencyPercent == 100, "Preview leaked into autosave");
        Check(((TextBlock)board.Weekdays.Children[0]).Text == "周日" && board.Days.Children.Count == 42, "Wrong first day");
        var look = board.Look with { Text = Colors.Blue, Grid = Colors.Pink, Background = Colors.Black };
        board.ApplyLook(look, 100);
        var cell = (DockPanel)((Border)board.Days.Children[0]).Child;
        var number = (TextBlock)cell.Children[0];
        Check(number.Text.StartsWith("1") && number.FontSize == 20, "Sunday date alignment");
        var lines = (StackPanel)((ScrollViewer)cell.Children[1]).Content;
        var rows = lines.Children.Cast<TextBlock>().ToArray();
        Check(rows[0].FontSize == 16 && rows[0].Margin.Bottom == 8 && rows.Select(r => ((SolidColorBrush)r.Foreground).Color)
            .SequenceEqual([Colors.Blue, Colors.Red, Colors.DarkGray]), "Task color priority or spacing");
        dialog.Close();
        Check(board.Look == initial.Style && board.TransparencyPercent == initial.Transparency && changes == 0, "Cancel failed");
        store.WriteSettings(initial with { Style = look });
        Check(store.ReadSettings().Style == look, "Appearance persistence");
        Console.WriteLine("PASS: PC-4 preview, cancel, Sunday alignment, font sizes, spacing, color priority and settings storage");
    }
}
