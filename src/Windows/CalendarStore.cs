using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using Rectangle = System.Drawing.Rectangle;

namespace Calendar;

internal record Appearance(int DateSize = 14, int TaskSize = 13, int Spacing = 3, bool Sunday = false,
    int Fade = 0, Color? Text = null, Color? Grid = null, Color? Background = null);

internal record DesktopSettings(int Transparency = 65, bool Locked = true, string? Monitor = null, Rectangle Bounds = default)
{
    public Appearance Style { get; init; } = new();
}

internal sealed class CalendarStore : IDisposable
{
    private readonly SqliteConnection connection;
    private long revision;
    private readonly Backups? backups;

    static CalendarStore() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    public CalendarStore(string path, Backups? backups = null)
    {
        this.backups = backups;
        if (path != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = path, Pooling = false, DefaultTimeout = 2, ForeignKeys = true
        }.ToString());
        try
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "PRAGMA user_version";
            var version = (long)command.ExecuteScalar()!;
            if (version == 0)
            {
                command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table'";
                if ((long)command.ExecuteScalar()! != 0) throw new InvalidDataException("该文件不是本程序创建的日历数据库。");
                command.CommandText = """
                    CREATE TABLE days(day TEXT PRIMARY KEY, background TEXT);
                    CREATE TABLE lines(day TEXT REFERENCES days(day) ON DELETE CASCADE, position INTEGER,
                        id TEXT NOT NULL, title TEXT NOT NULL, done INTEGER NOT NULL, ink TEXT, frequency INTEGER NOT NULL,
                        moved_from TEXT, PRIMARY KEY(day,position), UNIQUE(day,id));
                    CREATE TABLE rules(position INTEGER PRIMARY KEY, start_day TEXT NOT NULL, end_day TEXT,
                        id TEXT NOT NULL, title TEXT NOT NULL, ink TEXT, frequency INTEGER NOT NULL);
                    CREATE TABLE skipped(day TEXT, id TEXT, PRIMARY KEY(day,id));
                    CREATE TABLE desktop(id INTEGER PRIMARY KEY CHECK(id=1), transparency INTEGER NOT NULL,
                        locked INTEGER NOT NULL, monitor TEXT, x INTEGER, y INTEGER, width INTEGER, height INTEGER);
                    CREATE TABLE changes(revision INTEGER NOT NULL);
                    INSERT INTO changes VALUES(0);
                    PRAGMA user_version=1;
                    """;
                command.ExecuteNonQuery();
            }
            // PC-3 preview databases share the v2 task schema. Leave their extra table untouched.
            else if (version is not (1 or 2 or 3)) throw new InvalidDataException($"无法读取数据库版本 {version}，请使用匹配的日历版本。");
            if (version < 2)
            {
                command.CommandText = """
                    ALTER TABLE rules ADD COLUMN step INTEGER NOT NULL DEFAULT 1 CHECK(step > 0);
                    ALTER TABLE rules ADD COLUMN weekdays INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE rules ADD COLUMN until_day TEXT;
                    ALTER TABLE rules ADD COLUMN anchor TEXT;
                    UPDATE rules SET anchor=start_day;
                    ALTER TABLE lines ADD COLUMN step INTEGER NOT NULL DEFAULT 1 CHECK(step > 0);
                    ALTER TABLE lines ADD COLUMN weekdays INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE lines ADD COLUMN until_day TEXT;
                    PRAGMA user_version=2;
                    """;
                command.ExecuteNonQuery();
            }
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS original_dates(day TEXT PRIMARY KEY REFERENCES days(day) ON DELETE CASCADE,
                    created_ms INTEGER, modified_ms INTEGER);
                CREATE TABLE IF NOT EXISTS restore_status(id INTEGER PRIMARY KEY CHECK(id=1), pending INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS appearance(id INTEGER PRIMARY KEY CHECK(id=1), date_size INTEGER,
                    task_size INTEGER, spacing INTEGER, sunday INTEGER, fade INTEGER, text_color TEXT, grid_color TEXT, background TEXT);
                """;
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void Dispose() => connection.Dispose();

    private static string Date(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateTime DayAt(SqliteDataReader row, int i) =>
        DateTime.ParseExact(row.GetString(i), "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static Schedule PlanAt(SqliteDataReader row, int i) =>
        new(row.GetInt32(i), row.GetInt32(i + 1), row.IsDBNull(i + 2) ? null : DayAt(row, i + 2));
    private static Color? ColorAt(SqliteDataReader row, int i) =>
        row.IsDBNull(i) ? null : (Color)ColorConverter.ConvertFromString(row.GetString(i));

    private static void Execute(SqliteCommand command, string sql, params object?[] values)
    {
        command.CommandText = sql;
        command.Parameters.Clear();
        for (int i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"@p{i}", values[i] ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public bool PendingPhoneRestore
    {
        get
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT pending FROM restore_status WHERE id=1";
            return command.ExecuteScalar() is 1L;
        }
    }

    public DesktopSettings ReadSettings(SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT transparency,locked,monitor,x,y,width,height,date_size,task_size,spacing,sunday,fade,text_color,grid_color,background
            FROM desktop LEFT JOIN appearance USING(id) WHERE desktop.id=1
            """;
        using var row = command.ExecuteReader();
        if (!row.Read()) return new();
        return new(row.GetInt32(0), row.GetBoolean(1), row.IsDBNull(2) ? null : row.GetString(2),
            new Rectangle(row.GetInt32(3), row.GetInt32(4), row.GetInt32(5), row.GetInt32(6)))
        {
            Style = row.IsDBNull(7) ? new() : new(row.GetInt32(7), row.GetInt32(8), row.GetInt32(9),
                row.GetBoolean(10), row.GetInt32(11), ColorAt(row, 12), ColorAt(row, 13), ColorAt(row, 14))
        };
    }

    public void WriteSettings(DesktopSettings settings)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        WriteSettings(command, settings);
        transaction.Commit();
    }

    private static void WriteSettings(SqliteCommand command, DesktopSettings settings)
    {
        var bounds = settings.Bounds;
        Execute(command, "INSERT OR REPLACE INTO desktop VALUES(1,@p0,@p1,@p2,@p3,@p4,@p5,@p6)",
            settings.Transparency, settings.Locked, settings.Monitor, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        var style = settings.Style;
        Execute(command, "INSERT OR REPLACE INTO appearance VALUES(1,@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)",
            style.DateSize, style.TaskSize, style.Spacing, style.Sunday, style.Fade,
            style.Text?.ToString(), style.Grid?.ToString(), style.Background?.ToString());
    }

    public Planner.State Load()
    {
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT revision FROM changes";
        revision = (long)command.ExecuteScalar()!;
        var days = new Dictionary<DateTime, Day>();
        var rules = new List<Planner.Series>();
        var skipped = new HashSet<(DateTime, Guid)>();
        command.CommandText = """
            SELECT d.day,d.background,l.id,l.title,l.done,l.ink,l.frequency,l.moved_from,l.step,l.weekdays,l.until_day
            FROM days d LEFT JOIN lines l ON d.day=l.day ORDER BY d.day,l.position
            """;
        using (var row = command.ExecuteReader())
        {
            var lines = new List<Entry>();
            DateTime? current = null;
            Color? background = null;
            while (row.Read())
            {
                var day = DayAt(row, 0);
                if (current != day)
                {
                    if (current.HasValue) days[current.Value] = new(lines.ToArray(), background);
                    lines.Clear();
                    current = day;
                    background = ColorAt(row, 1);
                }
                if (!row.IsDBNull(2)) lines.Add(new Entry(row.GetString(3), row.GetBoolean(4), ColorAt(row, 5), (Repeat)row.GetInt32(6))
                    { Id = row.GetGuid(2), MovedFromSeries = row.IsDBNull(7) ? null : row.GetGuid(7), Plan = PlanAt(row, 8) });
            }
            if (current.HasValue) days[current.Value] = new(lines.ToArray(), background);
        }
        command.CommandText = "SELECT day,created_ms,modified_ms FROM original_dates";
        using (var row = command.ExecuteReader())
            while (row.Read())
            {
                var date = DayAt(row, 0);
                days[date] = days[date] with { OriginalCreatedMs = row.IsDBNull(1) ? null : row.GetInt64(1),
                    OriginalModifiedMs = row.IsDBNull(2) ? null : row.GetInt64(2) };
            }
        command.CommandText = "SELECT start_day,end_day,id,title,ink,frequency,step,weekdays,until_day,anchor FROM rules ORDER BY position";
        using (var row = command.ExecuteReader())
            while (row.Read()) rules.Add(new(DayAt(row, 0), row.IsDBNull(1) ? null : DayAt(row, 1),
                new Entry(row.GetString(3), false, ColorAt(row, 4), (Repeat)row.GetInt32(5))
                    { Id = row.GetGuid(2), Plan = PlanAt(row, 6) }) { Anchor = DayAt(row, 9) });
        command.CommandText = "SELECT day,id FROM skipped";
        using (var row = command.ExecuteReader())
            while (row.Read()) skipped.Add((DayAt(row, 0), row.GetGuid(1)));
        transaction.Commit();
        return new(days, rules, skipped);
    }

    public void Write(Planner.State before, Planner.State after, DesktopSettings? restore = null, bool migration = false)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE changes SET revision=revision+1 WHERE revision=@version";
        command.Parameters.AddWithValue("@version", revision);
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException("数据已被其他程序修改，请保留草稿内容并重新打开日历。");

        Backup Snapshot() => Backup.Create(before, ReadSettings(transaction));
        backups?.Daily(DateTime.Today, Snapshot);
        if (restore != null)
        {
            if (backups == null) throw new InvalidDataException("未配置恢复前备份目录。");
            backups.BeforeRestore(Snapshot());
            if (!migration)
            {
                WriteSettings(command, restore);
                Execute(command, "INSERT OR REPLACE INTO restore_status VALUES(1,1)");
            }
        }

        foreach (var date in before.Days.Keys.Union(after.Days.Keys))
        {
            var day = after.Days.GetValueOrDefault(date);
            if (ReferenceEquals(day, before.Days.GetValueOrDefault(date))) continue;
            string key = Date(date);
            Execute(command, "DELETE FROM days WHERE day=@p0", key);
            if (day == null || (day.Lines.Length == 0 && day.Background == null)) continue;
            Execute(command, "INSERT INTO days VALUES(@p0,@p1)", key, day.Background?.ToString());
            if (day.OriginalCreatedMs != null || day.OriginalModifiedMs != null)
                Execute(command, "INSERT INTO original_dates VALUES(@p0,@p1,@p2)", key, day.OriginalCreatedMs, day.OriginalModifiedMs);
            for (int i = 0; i < day.Lines.Length; i++)
            {
                var line = day.Lines[i];
                Execute(command, "INSERT INTO lines VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10)", key, i,
                    line.Id, line.Title, line.Done, line.Ink?.ToString(), (int)line.Repeat, line.MovedFromSeries,
                    line.Plan.Interval, line.Plan.Weekdays, line.Plan.Until is DateTime end ? Date(end) : null);
            }
        }
        if (!before.Rules.SequenceEqual(after.Rules))
        {
            Execute(command, "DELETE FROM rules");
            for (int i = 0; i < after.Rules.Count; i++)
            {
                var rule = after.Rules[i];
                var task = rule.Template;
                Execute(command, "INSERT INTO rules VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10)", i, Date(rule.Start),
                    rule.End.HasValue ? Date(rule.End.Value) : null, task.Id, task.Title, task.Ink?.ToString(), (int)task.Repeat,
                    task.Plan.Interval, task.Plan.Weekdays, task.Plan.Until is DateTime end ? Date(end) : null, Date(rule.Anchor));
            }
        }
        foreach (var (date, id) in before.Skipped.Except(after.Skipped))
            Execute(command, "DELETE FROM skipped WHERE day=@p0 AND id=@p1", Date(date), id);
        foreach (var (date, id) in after.Skipped.Except(before.Skipped))
            Execute(command, "INSERT INTO skipped VALUES(@p0,@p1)", Date(date), id);
        transaction.Commit();
        revision++;
    }
}
