using System.IO;
using System.Windows.Controls;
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
    static void Main()
    {
        RecurrenceChecks.Run();
        var path = Path.Combine(Path.GetTempPath(), $"calendar-check-{Guid.NewGuid():N}.db");
        var first = new DateTime(2026, 12, 31);
        var next = first.AddDays(1);
        var task = new Entry("中文 ' SQLite", true, Colors.Blue);
        var daily = new Entry("每日", false, Colors.Red, Repeat.Daily);
        var settings = new DesktopSettings(100, false, "test", new System.Drawing.Rectangle(-800, 0, 800, 600));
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
            using (var store = new CalendarStore(path))
            {
                var planner = new Planner(store);
                Check(!planner.Undo(), "Undo history survived restart");
                var day = planner.Read(first);
                Check(day.Background == Colors.Pink && day.Lines is [var a, { Blank: true }, var b, { Blank: true }]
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
}
