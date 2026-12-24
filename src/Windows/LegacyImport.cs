using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Microsoft.Data.Sqlite;

namespace Calendar;

internal sealed class LegacyImport
{
    internal record Issue(string Table, string Reason, Dictionary<string, object?> Original);
    private readonly Planner.State state = new([], [], []);
    public List<Issue> Issues { get; } = [];
    public int Imported { get; private set; }
    public int Skipped { get; private set; }
    public int Detached { get; private set; }
    public int Tasks { get; private set; }
    public int Rules => state.Rules.Count;
    public int Checks { get; private set; }
    public int Skips => state.Skipped.Count;
    public IEnumerable<Color> Backgrounds => state.Days.Values.Where(d => d.Background.HasValue)
        .Select(d => d.Background!.Value).Distinct();

    public static Color Reverse(Color c) => Color.FromRgb(c.B, c.G, c.R);

    public Backup Prepare(DesktopSettings desktop, bool bgr)
    {
        if (Imported == 0) throw new InvalidDataException("没有可迁移的日程。");
        var copy = state.Copy();
        if (bgr)
            foreach (var (date, day) in state.Days)
                if (day.Background is Color c) copy.Days[date] = day with { Background = Reverse(c) };
        return Backup.Create(copy, desktop);
    }

    public static LegacyImport Parse(string path)
    {
        var result = new LegacyImport();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.GetFullPath(path), Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
        }.ToString());
        db.Open();
        using var transaction = db.BeginTransaction(deferred: true);
        Read("item_table", "it_id", result.Item);
        Read("event_table", "ev_id", result.Event);
        return result;

        void Read(string table, string key, Func<SqliteDataReader, bool> parse)
        {
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT * FROM {table} ORDER BY {key}";
            using var row = command.ExecuteReader();
            while (row.Read())
            {
                try
                {
                    if (parse(row)) result.Imported++;
                    else result.Skipped++;
                }
                catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or OverflowException)
                {
                    var raw = new Dictionary<string, object?>();
                    for (int i = 0; i < row.FieldCount; i++) raw[row.GetName(i)] = row.IsDBNull(i) ? null : row.GetValue(i);
                    result.Issues.Add(new(table, e.Message, raw));
                }
            }
        }
    }

    private static string Decode(string value) => value.Replace("|&lt;|", "<").Replace("|&gt;|", ">").Replace("|&quot;|", "\"");
    private static DateTime Date(string text, string format = "yyyyMMdd") =>
        DateTime.ParseExact(text, format, CultureInfo.InvariantCulture);

    private static long? Stamp(string text) => string.IsNullOrWhiteSpace(text) ? null :
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal).ToUnixTimeMilliseconds();

    private static Color Rgb(string value)
    {
        if (value.Length != 6) throw new FormatException("颜色不是六位十六进制值。");
        int n = int.Parse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return Color.FromRgb((byte)(n >> 16), (byte)(n >> 8), (byte)n);
    }

    private static Entry Line(string text)
    {
        text = Decode(text).Trim();
        bool done = text.StartsWith("[+]", StringComparison.Ordinal);
        if (done) text = text[3..].TrimStart();
        Color? ink = null;
        if (text.StartsWith("<font ", StringComparison.OrdinalIgnoreCase))
        {
            var match = Regex.Match(text, "^<font color=\"#([0-9a-f]{6})\">(.*)</font>$", RegexOptions.IgnoreCase);
            if (!match.Success) throw new FormatException("无法识别文字颜色标签。");
            ink = Rgb(match.Groups[1].Value);
            text = match.Groups[2].Value;
            if (!done && text.StartsWith("[+]", StringComparison.Ordinal)) { done = true; text = text[3..]; }
        }
        return new(text.Trim(), done, ink);
    }

    private bool Item(SqliteDataReader row)
    {
        var date = Date(row["it_unique_id"].ToString()!, "'dkcal_mdays_'yyyyMMdd");
        var bg = row["it_bgcolor"].ToString()!;
        var lines = row["it_content"].ToString()!.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Line).Where(t => !t.Blank).ToArray();
        if (lines.Length == 0 && bg == "") return false;
        var day = new Day(lines, bg == "" ? null : Rgb(bg)) {
            OriginalCreatedMs = Stamp(row["it_cdate"].ToString()!), OriginalModifiedMs = Stamp(row["it_mdate"].ToString()!)
        };
        if (!state.Days.TryAdd(date, day)) throw new FormatException("日期重复。");
        Tasks += lines.Length;
        return true;
    }

    private static string? Field(JsonElement obj, string name) => obj.TryGetProperty(name, out var value) ? value.GetString() : null;

    private bool Event(SqliteDataReader row)
    {
        if (row["ev_status"].ToString() != "1") return false;
        var start = Date(row["ev_start_date"].ToString()!.Split('T', ' ')[0], "yyyy-MM-dd");
        var line = Line(row["ev_content"].ToString()!);
        if (line.Blank || line.Title.IndexOfAny(['\r', '\n']) >= 0) throw new FormatException("重复任务标题为空或包含多行。");
        using var recurrence = JsonDocument.Parse(Decode(row["ev_recurrence"].ToString()!));
        if (!recurrence.RootElement.TryGetProperty("RRULE", out var rule)) throw new FormatException("缺少 RRULE。");
        var freq = Field(rule, "FREQ");
        var repeat = freq switch {
            "DAILY" or "CUSTOMDAY" => Repeat.Daily, "WEEKLY" or "CUSTOMWEEK" => Repeat.Weekly,
            _ => throw new FormatException("不支持的重复周期。")
        };
        int step = 1;
        if (rule.TryGetProperty("CUSTOMCOUNT", out var count)) step = int.Parse(count.ToString(), CultureInfo.InvariantCulture);
        else if (freq is "CUSTOMDAY" or "CUSTOMWEEK") throw new FormatException("缺少自定义间隔。");
        if (step < 1) throw new FormatException("重复间隔必须为正数。");
        int mask = 0;
        foreach (var code in (Field(rule, "BYWEEK") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int index = Array.IndexOf(new[] { "SU", "MO", "TU", "WE", "TH", "FR", "SA" }, code);
            if (index < 0 || repeat != Repeat.Weekly) throw new FormatException("星期设置无效。");
            mask |= 1 << index;
        }
        DateTime? until = Field(rule, "UNTIL") is { Length: > 0 } end ? Date(end.Split('T')[0]) : null;
        if (until < start) throw new FormatException("截止日早于开始日。");
        var task = line with { Done = false, Repeat = repeat, Plan = new(step, mask, until) };
        var series = new Planner.Series(start, null, task);
        var info = Decode(row["ev_info"].ToString()!);
        using var history = JsonDocument.Parse(string.IsNullOrWhiteSpace(info) ? "{}" : info);
        HashSet<DateTime> Dates(string key) => (Field(history.RootElement, key) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => Date(s)).ToHashSet();
        var done = Dates("CMPEDATE");
        if (line.Done) done.Add(start);
        var skipped = Dates("DELDATE");
        done.ExceptWith(skipped);

        // Only publish a rule after both history lists have parsed successfully.
        state.Rules.Add(series);
        foreach (var date in skipped) state.Skipped.Add((date, task.Id));
        foreach (var date in done)
        {
            var day = state.Days.GetValueOrDefault(date) ?? new Day([]);
            var entry = task with { Done = true };
            if (!series.Occurs(date)) { entry = new(line.Title, true, line.Ink); Detached++; }
            state.Days[date] = day with { Lines = [.. day.Lines, entry] };
            Checks++;
        }
        return true;
    }
}
