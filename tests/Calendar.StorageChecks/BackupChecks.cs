using Calendar;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Windows.Media;

internal static class BackupChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("Calendar-PC5-");
        var path = Path.Combine(folder.FullName, "test.db");
        var archives = new Backups(Path.Combine(folder.FullName, "auto"));
        var manual = Path.Combine(folder.FullName, "manual.json");
        var settings = new DesktopSettings(71, false, "副屏", new System.Drawing.Rectangle(-1500, 30, 900, 700))
            { Style = new(19, 17, 6, true, 35, Colors.Red, Colors.Aquamarine, Colors.Navy) };
        var date = new DateTime(2026, 11, 15);
        var daily = new Entry("打卡", true, Colors.Pink, Repeat.Daily) { Plan = new(2, 0, date.AddDays(30)) };
        var plain = new Entry("中文 \"test\"");
        try
        {
            using (var db = new CalendarStore(path, archives))
            {
                var p = new Planner(db);
                db.WriteSettings(settings);
                Check(!Directory.Exists(archives.Folder), "Startup created a daily snapshot");
                p.Save(date, new([plain, daily], Colors.LightBlue), []);
                p.Move(date.AddDays(2), 0, date.AddDays(4), 0);
                var first = Backup.Read(Directory.GetFiles(archives.Folder).Single());
                Check(first.ToState().Days.Count == 0 && first.Desktop == settings, "First snapshot overwritten or wrong settings");
                p.Snapshot().Export(manual);
                var backup = Backup.Read(manual);
                var copy = backup.ToState();
                Check(backup.Desktop == settings && copy.Days[date].Lines.SequenceEqual([plain, daily]) && copy.Days[date].Background == Colors.LightBlue,
                    "JSON round trip failed");
                Check(Planner.Read(copy, date.AddDays(2)).Lines.Length == 0 && Planner.Read(copy, date.AddDays(4)).Lines.Length == 2,
                    "Exceptions or moved instance lost");
                var dialog = new BackupDialog(archives, p.Snapshot, false, _ => throw new Exception("Preview modified data"));
                Check(dialog.Copy.IsEnabled && dialog.Replace.IsEnabled, "Backup list failed");
                dialog.Close();
                var damaged = Path.Combine(folder.FullName, "broken.json");
                File.WriteAllText(damaged, "{\"Format\":\"SolCalendar-PC/1\"}");
                try { Backup.Read(damaged); throw new Exception("Incomplete JSON accepted"); }
                catch (InvalidDataException) { }
                var legacy = db.Load();
                legacy.Days[date] = new([plain, new("  "), daily]);
                Check(Backup.Create(legacy, settings).ToState().Days[date].Lines.SequenceEqual([plain, daily]), "Legacy empty rows invalidated backup");
                for (int i = 1; i <= 9; i++) archives.Daily(DateTime.Today.AddDays(i), p.Snapshot);
                Check(Directory.GetFiles(archives.Folder, "daily-*.json").Length == 7, "Retention failed");
                p.Save(date, new([daily]), []);
                db.WriteSettings(new());
                try
                {
                    p.Restore(backup with { Days = [backup.Days[0], backup.Days[0]] });
                    throw new Exception("Invalid backup accepted");
                }
                catch (InvalidDataException) { }
                using var fault = new SqliteConnection($"Data Source={path};Pooling=False");
                fault.Open();
                using var cmd = fault.CreateCommand();
                cmd.CommandText = "CREATE TRIGGER fail_restore BEFORE INSERT ON lines BEGIN SELECT RAISE(ABORT, 'test'); END";
                cmd.ExecuteNonQuery();
                try { p.Restore(backup); throw new Exception("Trigger did not fire"); }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { }
                Check(!db.PendingPhoneRestore && db.ReadSettings() == new DesktopSettings() && db.Load().Days[date].Lines.Length == 1,
                    "Restore did not roll back");
                cmd.CommandText = "DROP TRIGGER fail_restore";
                cmd.ExecuteNonQuery();
                p.Restore(backup);
                Check(!p.Undo() && p.Read(date).Lines.SequenceEqual([plain, daily]), "Restore retained stale undo");
                var safety = Directory.GetFiles(archives.Folder, "restore-*.json");
                Check(safety.Length == 2 && safety.All(f => Backup.Read(f).ToState().Days[date].Lines.Length == 1), "Safety copy lost");
            }
            using var reopened = new CalendarStore(path, archives);
            Check(reopened.PendingPhoneRestore && reopened.ReadSettings() == settings && new Planner(reopened).Read(date).Lines.SequenceEqual([plain, daily]),
                "Restored data did not survive restart");
            Console.WriteLine("PASS: PC-5 daily retention, JSON round trip, preview, validation, rollback, safety copy and pending restore");
        }
        finally { folder.Delete(true); }
    }
}
