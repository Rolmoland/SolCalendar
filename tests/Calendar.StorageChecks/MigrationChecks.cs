using Calendar;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Windows.Media;

internal static class MigrationChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public static void Run(string? sample)
    {
        var folder = Directory.CreateTempSubdirectory("Calendar-PC6-");
        var path = Path.Combine(folder.FullName, "target.db");
        var source = Path.Combine(folder.FullName, "old.db");
        var backups = new Backups(Path.Combine(folder.FullName, "backups"));
        var date = new DateTime(2026, 1, 5);
        try
        {
            using (var db = new CalendarStore(path, backups))
            {
                using (var fixture = new SqliteConnection($"Data Source={source};Pooling=False"))
                {
                    fixture.Open();
                    using var sql = fixture.CreateCommand();
                    sql.CommandText = """
                        CREATE TABLE item_table(it_id,it_unique_id,it_bgcolor,it_content,it_cdate,it_mdate);
                        CREATE TABLE event_table(ev_id,ev_status,ev_start_date,ev_content,ev_recurrence,ev_info);
                        INSERT INTO item_table VALUES(1,'dkcal_mdays_20260105','2424F1',char(10)||'<font color="#0000FF">[+]A|&lt;|B</font>'||char(13,10,10)||'C','','1970-01-01T00:00:01.000000Z');
                        INSERT INTO item_table VALUES(2,'bad','','original','','');
                        INSERT INTO event_table VALUES(1,1,'2026-01-05T00:00:00.000+0800','week','{"RRULE":{"FREQ":"CUSTOMWEEK","CUSTOMCOUNT":2,"BYWEEK":"MO,WE","UNTIL":"20260121T235959"}}','{|&quot;|CMPEDATE|&quot;|:"20260107,20260107,20260122","DELDATE":"20260119"}');
                        INSERT INTO event_table VALUES(2,2,'','','','');
                        INSERT INTO event_table VALUES(3,1,'2026-01-05','broken','{"RRULE":{"FREQ":"DAILY"}}','{"DELDATE":"bad"}');
                        """;
                    sql.ExecuteNonQuery();
                }
                var bytes = File.ReadAllBytes(source);
                var dialog = new MigrationDialog(new(), _ => throw new Exception("Preview overwrote data"));
                var reports = Path.Combine(folder.FullName, "reports");
                dialog.PreviewFile(source, reports);
                Check(!dialog.Apply.IsEnabled && Directory.GetFiles(reports).Length == 1, "Missing color choice or report");
                dialog.Bgr.IsChecked = true;
                Check(dialog.Apply.IsEnabled, "Color choice ignored");
                dialog.PreviewFile(source, reports);
                Check(!dialog.Apply.IsEnabled, "Stale preview selection");
                dialog.Close();
                var result = LegacyImport.Parse(source);
                Check(bytes.SequenceEqual(File.ReadAllBytes(source)), "Source modified");
                Check(result.Imported == 2 && result.Skipped == 1 && result.Issues.Count == 2 && result.Rules == 1 &&
                    (string?)result.Issues[0].Original["it_content"] == "original", "Wrong import counts or error content");
                var planner = new Planner(db);
                planner.Save(date, new([new("before")]), []);
                var backup = result.Prepare(new(), true);
                using var fault = new SqliteConnection($"Data Source={path};Pooling=False");
                fault.Open();
                using var command = fault.CreateCommand();
                command.CommandText = "CREATE TRIGGER fail BEFORE INSERT ON skipped BEGIN SELECT RAISE(ABORT,'test'); END";
                command.ExecuteNonQuery();
                try { planner.Restore(backup, true); throw new Exception("Missing rollback"); }
                catch (SqliteException e) when (e.SqliteErrorCode == 19) { }
                Check(db.Load().Days[date].Lines.Single().Title == "before" && planner.Read(date).Lines.Length == 1, "Rollback failed");
                command.CommandText = "DROP TRIGGER fail";
                command.ExecuteNonQuery();
                planner.Restore(backup, true);
                Check(!planner.Undo() && !db.PendingPhoneRestore, "Unexpected restore flags");
            }
            using var reopened = new CalendarStore(path, backups);
            var p = new Planner(reopened);
            var d = p.Read(date);
            var exported = Path.Combine(folder.FullName, "roundtrip.json");
            p.Snapshot().Export(exported);
            Check(Backup.Read(exported).ToState().Days[date].OriginalModifiedMs == 1000, "Lost source timestamp in backup");
            Check(d.Background == Color.FromRgb(241,36,36) && d.OriginalModifiedMs == 1000 && d.Lines.Length == 3 &&
                d.Lines[0].Done && d.Lines[0].Ink == Colors.Blue && d.Lines[0].Title == "A<B", "Day data incorrect");
            Check(p.Read(date.AddDays(2)).Lines.Single().Done && p.Read(date.AddDays(7)).Lines.Length == 0 &&
                p.Read(date.AddDays(14)).Lines.Length == 0 && p.Read(date.AddDays(16)).Lines.Length == 1 &&
                p.Read(date.AddDays(17)).Lines.Single().Repeat == Repeat.None && p.Read(date.AddDays(28)).Lines.Length == 0, "History incorrect");
            if (sample != null)
            {
                var r = LegacyImport.Parse(sample);
                Console.WriteLine($"Source: imported={r.Imported}, skipped={r.Skipped}, errors={r.Issues.Count}, tasks={r.Tasks}, rules={r.Rules}, checks={r.Checks}, detached={r.Detached}, skips={r.Skips}");
                p.Restore(r.Prepare(new(), true), true);
                var snapshot = reopened.Load();
                Check(snapshot.Rules.Count == r.Rules && snapshot.Skipped.Count == r.Skips &&
                    snapshot.Days.Values.Sum(day => day.Lines.Length) == r.Tasks + r.Checks, "Sample data lost");
            }
            Console.WriteLine("PASS: PC-6 migration, original rows, recurrence, history, rollback and restart");
        }
        finally { folder.Delete(true); }
    }
}
