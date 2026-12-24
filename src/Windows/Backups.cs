using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Windows.Media;

namespace Calendar;

internal record BackupDay(DateTime Date, Day Content);
internal record BackupSkip(DateTime Date, Guid Id);
internal record Backup(string Format, DateTimeOffset Created, DesktopSettings Desktop,
    BackupDay[] Days, Planner.Series[] Rules, BackupSkip[] Skipped)
{
    private const string FormatName = "SolCalendar-PC/1";

    public static Backup Create(Planner.State state, DesktopSettings desktop) => new(FormatName, DateTimeOffset.Now,
        desktop, state.Days.OrderBy(pair => pair.Key).Select(pair => new BackupDay(pair.Key, pair.Value.WithoutBlankLines())).ToArray(),
        state.Rules.ToArray(), state.Skipped.Select(pair => new BackupSkip(pair.Item1, pair.Item2)).ToArray());

    public Planner.State ToState()
    {
        if (Format != FormatName || Created == default || Days == null || Rules == null || Skipped == null)
            throw new InvalidDataException("备份格式或版本不受支持。");
        if (Desktop?.Style is not { } style || Desktop.Transparency is < 0 or > 100 ||
            style.DateSize is < 10 or > 26 || style.TaskSize is < 10 or > 26 || style.Spacing is < 0 or > 16 ||
            style.Fade is < 0 or > 90 || Desktop.Bounds.Width < 0 || Desktop.Bounds.Height < 0)
            throw new InvalidDataException("备份中的桌面设置无效。");

        var days = new Dictionary<DateTime, Day>();
        foreach (var day in Days)
        {
            if (day?.Content?.Lines == null || !days.TryAdd(day.Date, day.Content))
                throw new InvalidDataException("备份中的日期重复或缺少日程。");
            var ids = new HashSet<Guid>();
            foreach (var entry in day.Content.Lines)
            {
                CheckEntry(entry);
                if (!ids.Add(entry.Id)) throw new InvalidDataException($"{day.Date:yyyy-MM-dd} 存在重复任务 ID。");
            }
        }
        foreach (var rule in Rules)
        {
            if (rule == null || rule.End < rule.Start || rule.Anchor > rule.Start)
                throw new InvalidDataException("重复规则日期无效。");
            CheckEntry(rule.Template);
            if (rule.Template.Repeat == Repeat.None || rule.Template.Done || rule.Template.MovedFromSeries != null)
                throw new InvalidDataException("重复模板无效。");
        }
        foreach (var group in Rules.GroupBy(rule => rule.Template.Id))
        {
            DateTime? previousEnd = null;
            foreach (var rule in group.OrderBy(rule => rule.Start))
            {
                if (rule.Start <= previousEnd) throw new InvalidDataException("同一任务的重复规则日期重叠。");
                previousEnd = rule.End ?? DateTime.MaxValue;
            }
        }
        var skipped = new HashSet<(DateTime, Guid)>();
        foreach (var skip in Skipped)
            if (skip == null || skip.Id == Guid.Empty || !skipped.Add((skip.Date, skip.Id)))
                throw new InvalidDataException("跳过记录无效或重复。");
        return new(days, new(Rules), skipped);
    }

    private static void CheckEntry(Entry entry)
    {
        if (entry == null || entry.Blank || entry.Id == Guid.Empty || entry.Title.IndexOfAny(['\r', '\n']) >= 0 ||
            !Enum.IsDefined(entry.Repeat) || entry.Plan.Interval < 1 || entry.Plan.Weekdays is < 0 or > 127)
            throw new InvalidDataException("任务文字、编号或重复间隔无效。");
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { info =>
        {
            foreach (var property in info.Properties)
            {
                if (info.Type == typeof(Day) && property.Name is nameof(Day.OriginalCreatedMs) or nameof(Day.OriginalModifiedMs))
                {
                    property.ShouldSerialize = (_, value) => value != null;
                    continue;
                }
                if (property.Set != null)
                    property.IsRequired = true;
            }
        } } },
        Converters = { new ColorJson(), new DayJson() }
    };

    private sealed class ColorJson : JsonConverter<Color>
    {
        public override Color Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.GetString() is not { Length: 9 } value || value[0] != '#' ||
                !uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var argb))
                throw new JsonException("颜色格式无效。");
            return Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        }

        public override void Write(Utf8JsonWriter writer, Color value, JsonSerializerOptions options) =>
            writer.WriteStringValue($"#{value.A:X2}{value.R:X2}{value.G:X2}{value.B:X2}");
    }

    private sealed class DayJson : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            DateTime.TryParseExact(reader.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date : throw new JsonException("日期格式无效。");
        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    public static Backup Read(string path)
    {
        using var stream = File.OpenRead(path);
        try
        {
            return JsonSerializer.Deserialize<Backup>(stream, Options) ?? throw new InvalidDataException("备份为空。");
        }
        catch (JsonException error) { throw new InvalidDataException($"JSON 备份格式错误，位置 {error.Path}。", error); }
    }

    public void Export(string path, bool overwrite = true)
    {
        if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .json 文件。");
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, this, Options);
                stream.Flush(true);
            }
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed class Backups(string folder)
{
    public string Folder => folder;

    public void Daily(DateTime today, Func<Backup> snapshot)
    {
        string path = Path.Combine(folder, "daily-" + today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".json");
        if (File.Exists(path)) return;
        Directory.CreateDirectory(folder);
        snapshot().Export(path, false);
        var files = Directory.EnumerateFiles(folder, "daily-????-??-??.json")
            .Where(file => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file)[6..], "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
        foreach (var old in files.OrderDescending(StringComparer.Ordinal).Skip(7)) File.Delete(old);
    }

    public void BeforeRestore(Backup current)
    {
        Directory.CreateDirectory(folder);
        current.Export(Path.Combine(folder, $"restore-{DateTime.Now:yyyy-MM-dd-HHmmss-fff}-{Guid.NewGuid():N}.json"), false);
    }
}
