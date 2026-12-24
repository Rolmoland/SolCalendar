using Calendar;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

internal static class RecurrenceChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var monday = new DateTime(2026, 1, 5);
        var friday = monday.AddDays(4);
        var mask = Schedule.Bit(monday) | Schedule.Bit(friday);
        var weekly = new Entry("隔周", Repeat: Repeat.Weekly) { Plan = new(2, mask, friday.AddDays(14)) };
        var dialog = new RepeatDialog(weekly, monday, monday);
        Check(dialog.Result == weekly && dialog.Week.Children.Cast<ToggleButton>().Count(b => b.IsChecked == true) == 2,
            "Weekly settings not restored");
        dialog.Step.Text = "0";
        Check(!dialog.Apply.IsEnabled, "Invalid interval accepted");
        dialog.Step.Text = "2";
        Check(dialog.Apply.IsEnabled && dialog.Preview.Text.Contains("2026-01-19"), "Weekly preview failed");
        dialog.Close();

        using var db = new CalendarStore(":memory:");
        var p = new Planner(db);
        p.Save(monday, new([weekly]), []);
        p = new Planner(db);
        Check(Enumerable.Range(0, 45).Where(i => p.Read(monday.AddDays(i)).Lines.Length != 0)
            .SequenceEqual([0, 4, 14, 18]), "Week mask, interval or inclusive end failed");
        var daily = new Entry("间隔", Repeat: Repeat.Daily) { Plan = new(3) };
        p.Save(monday, new([weekly, daily]), []);
        p.Move(monday, 1, monday, 0);
        Check(p.Read(monday).Lines.SequenceEqual([daily, weekly]) && p.Read(monday.AddDays(18)).Lines.SequenceEqual([weekly, daily]),
            "Sort changed future order");
        p.Save(friday, new([weekly with { Done = true }]), []);
        p.Move(friday, 0, monday, 0);
        var moved = p.Read(monday).Lines[0];
        p.Move(monday, 0, friday.AddDays(14), 0);
        p = new Planner(db);
        Check(p.Read(friday.AddDays(14)).Lines.SequenceEqual([moved, weekly, daily]), "Second move lost identity or independent check-in");
        p.Save(monday, new([daily, weekly with { Title = "更新", Ink = Colors.Blue }]), new() { [weekly.Id] = Scope.All });
        Check(p.Read(friday).Lines.Length == 0 && p.Read(friday.AddDays(14)).Lines.Take(2).All(x => x.Title == "更新" && x.Ink == Colors.Blue)
            && p.Read(friday.AddDays(14)).Lines[0].Done, "Shared edits lost skips or moved status");
        p.Save(monday, new([daily]), new() { [weekly.Id] = Scope.All });
        Check(p.Read(friday.AddDays(14)).Lines.SequenceEqual([daily]) && p.Undo(), "Series deletion/undo failed");

        var jan = new DateTime(2028, 1, 31);
        var feb = jan.AddMonths(1);
        var monthly = new Entry("月末", Repeat: Repeat.Monthly);
        var yearly = new Entry("闰日", Repeat: Repeat.Yearly);
        using var db2 = new CalendarStore(":memory:");
        p = new Planner(db2);
        p.Save(jan, new([monthly with { Done = true }]), []);
        var renamed = monthly with { Title = "对账" };
        p.Save(feb, new([renamed, yearly]), new() { [monthly.Id] = Scope.Future });
        p = new Planner(db2);
        Check(p.Read(jan.AddMonths(2)).Lines.Single() == renamed && p.Read(feb.AddMonths(1)).Lines.Length == 0,
            "Editing February shifted monthly anchor");
        Check(p.Read(feb.AddYears(1)).Lines.Contains(yearly) && p.Read(feb.AddYears(4)).Lines.Contains(yearly), "Leap day not restored");
        p.Save(feb, new([daily with { Id = monthly.Id }, yearly]), new() { [monthly.Id] = Scope.Future });
        Check(p.Read(jan).Lines.Single().Done && p.Read(feb.AddDays(3)).Lines.Length == 1 && p.Read(feb.AddDays(1)).Lines.Length == 0,
            "Future cadence rewrite affected history");
        var today = DateTime.Today;
        using var db3 = new CalendarStore(":memory:");
        p = new Planner(db3);
        var yesterday = today.AddDays(-1);
        var history = daily with { Done = true, Plan = new(1) };
        p.Save(yesterday, new([history]), []);
        p.Save(yesterday, new([]), new() { [history.Id] = Scope.StopToday });
        Check(p.Read(yesterday).Lines.Single() == history && p.Read(today).Lines.Length == 0, "Stop today erased history");
        Check(p.Undo(), "Stop today undo failed");
        var plain = new Entry("普通");
        p.Save(today, new([plain, new Entry("") { Id = history.Id }]), new() { [history.Id] = Scope.One });
        Check(p.Read(today).Lines.SequenceEqual([plain]) && p.Read(today.AddDays(1)).Lines.Single().Id == history.Id,
            "Cleared recurring row left a gap or deleted future tasks");
        p.Save(today, new([plain, new("新任务")]), []);
        p.Move(today, 1, yesterday, 0);
        Check(p.Read(yesterday).Lines.Length == 2 && p.Read(today).Lines.SequenceEqual([plain]), "Reused blank aliased old series");
        var list = new StackPanel();
        for (int i = 0; i < 3; i++) list.Children.Add(new TextBlock { Height = 20 });
        list.Measure(new System.Windows.Size(100, 60));
        list.Arrange(new System.Windows.Rect(0, 0, 100, 60));
        Check(Board.DropPosition(list, 21, 0) == 0 && Board.DropPosition(list, 39, 0) == 1 &&
            Board.DropPosition(list, -1, 2) == 0 && Board.DropPosition(list, 61, -1) == 3, "Drag position off by one");
        Migration();
        Console.WriteLine("PASS: PC-2 dialog, interval, weekdays, end, sort, moves, history, month-end, leap day and v1 upgrade");
    }

    private static void Migration()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pc1-{Guid.NewGuid():N}.db");
        try
        {
            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE days(day TEXT PRIMARY KEY,background TEXT);
                    CREATE TABLE lines(day,position,id,title,done,ink,frequency,moved_from);
                    CREATE TABLE rules(position,start_day,end_day,id,title,ink,frequency);
                    CREATE TABLE skipped(day,id);
                    CREATE TABLE changes(revision);
                    INSERT INTO changes VALUES(1);
                    INSERT INTO days VALUES('2026-01-31',NULL);
                    INSERT INTO lines VALUES('2026-01-31',0,@id,'旧任务',1,NULL,3,NULL);
                    INSERT INTO rules VALUES(0,'2026-01-31',NULL,@id,'旧任务',NULL,3);
                    PRAGMA user_version=1;
                    """;
                cmd.Parameters.AddWithValue("@id", Guid.NewGuid());
                cmd.ExecuteNonQuery();
            }
            using var upgraded = new CalendarStore(path);
            var p = new Planner(upgraded);
            Check(p.Read(new(2026, 1, 31)).Lines.Single().Done && p.Read(new(2026, 2, 28)).Lines.Single().Title == "旧任务",
                "PC-1 migration lost check-in or recurrence");
        }
        finally { File.Delete(path); }
    }
}
