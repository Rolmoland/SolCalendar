using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Calendar;

internal enum Repeat { None, Daily, Weekly, Monthly, Yearly }
internal enum Scope { One, Future, All, StopToday }

internal readonly record struct Schedule(int Interval, int Weekdays = 0, DateTime? Until = null)
{
    public static int Bit(DateTime day) => 1 << (int)day.DayOfWeek;
    public static int MondayOffset(DateTime day) => ((int)day.DayOfWeek + 6) % 7;
}

internal record Entry(string Title, bool Done = false, Color? Ink = null, Repeat Repeat = Repeat.None)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Schedule Plan { get; init; } = new(1);
    public Guid? MovedFromSeries { get; init; }
    public Guid SeriesId => MovedFromSeries ?? Id;
    public bool Blank => string.IsNullOrWhiteSpace(Title);
    public Brush Foreground(bool paper) => Done ? (paper ? Brushes.Gray : Brushes.DarkGray)
        : Ink is Color color ? new SolidColorBrush(color) : paper ? Brushes.Black : Brushes.White;
}

internal record Day(Entry[] Lines, Color? Background = null)
{
    public long? OriginalCreatedMs { get; init; }
    public long? OriginalModifiedMs { get; init; }
    public Day WithoutBlankLines() => Lines.Any(line => line.Blank)
        ? this with { Lines = Lines.Where(line => !line.Blank).ToArray() } : this;
}

internal sealed class Planner
{
    internal record Series(DateTime Start, DateTime? End, Entry Template)
    {
        // A title or color edit splits the validity range, not the cadence.
        public DateTime Anchor { get; init; } = Start;
        public bool Occurs(DateTime day)
        {
            var plan = Template.Plan;
            if (day < Start || day > End || day > plan.Until) return false;
            int elapsed = (day - Anchor).Days;
            return Template.Repeat switch
            {
                Repeat.Daily => elapsed % plan.Interval == 0,
                Repeat.Weekly => (elapsed + Schedule.MondayOffset(Anchor)) / 7 % plan.Interval == 0 &&
                    ((plan.Weekdays == 0 ? Schedule.Bit(Anchor) : plan.Weekdays) & Schedule.Bit(day)) != 0,
                Repeat.Monthly => day.Day == Math.Min(Anchor.Day, DateTime.DaysInMonth(day.Year, day.Month)),
                Repeat.Yearly => day == Anchor.AddYears(day.Year - Anchor.Year),
                _ => false
            };
        }
    }

    internal record State(Dictionary<DateTime, Day> Days, List<Series> Rules, HashSet<(DateTime, Guid)> Skipped)
    {
        public State Copy() => new(new(Days), new(Rules), new(Skipped));
    }

    private readonly CalendarStore store;
    private State state;
    private Dictionary<DateTime, Day> days => state.Days;
    private List<Series> series => state.Rules;
    private HashSet<(DateTime, Guid)> skipped => state.Skipped;
    private readonly List<State> history = [];

    public Planner(CalendarStore store)
    {
        this.store = store;
        state = store.Load();
        // Older versions persisted blank rows. Normalize them before creating any undo history.
        State? cleaned = null;
        foreach (var (date, day) in state.Days)
        {
            var compact = day.WithoutBlankLines();
            if (ReferenceEquals(day, compact)) continue;
            cleaned ??= state.Copy();
            cleaned.Days[date] = compact;
        }
        if (cleaned != null)
        {
            store.Write(state, cleaned);
            state = cleaned;
        }
    }

    public DateTime AnchorFor(Entry task, DateTime date) => series.FirstOrDefault(s =>
        s.Template.Id == task.SeriesId && s.Start <= date && !(s.End < date))?.Anchor ?? date;

    public Day Read(DateTime date)
        => Read(state, date);

    internal static Day Read(State snapshot, DateTime date)
    {
        var day = snapshot.Days.GetValueOrDefault(date) ?? new Day([]);
        var lines = day.Lines.ToList();
        foreach (var rule in snapshot.Rules)
        {
            var task = rule.Template;
            if (rule.Occurs(date) && !snapshot.Skipped.Contains((date, task.Id)) && lines.All(x => x.Id != task.Id))
                lines.Add(task);
        }
        return day with { Lines = lines.ToArray() };
    }

    internal Backup Snapshot() => Backup.Create(state, store.ReadSettings());

    internal void Restore(Backup backup, bool migration = false)
    {
        var replacement = backup.ToState();
        store.Write(state, replacement, backup.Desktop, migration);
        state = replacement;
        history.Clear();
    }

    public bool Undo()
    {
        if (history.Count == 0) return false;
        store.Write(state, history[^1]);
        state = history[^1];
        history.RemoveAt(history.Count - 1);
        return true;
    }

    private void Commit(Action change)
    {
        var before = state;
        state = before.Copy();
        try
        {
            change();
            store.Write(before, state);
        }
        catch
        {
            state = before;
            throw;
        }
        history.Add(before);
        if (history.Count > 20) history.RemoveAt(0);
    }

    public void Move(DateTime from, int index, DateTime to, int position) => Commit(() =>
    {
        var day = Read(from);
        var rows = day.Lines.ToList();
        var entry = rows[index];
        rows.RemoveAt(index);
        days[from] = day with { Lines = rows.ToArray() };
        if (from != to && entry.Repeat != Repeat.None && entry.MovedFromSeries == null)
        {
            skipped.Add((from, entry.Id));
            entry = entry with { Id = Guid.NewGuid(), MovedFromSeries = entry.SeriesId };
        }
        var target = from == to ? days[from] : Read(to);
        rows = target.Lines.ToList();
        rows.Insert(Math.Min(position, rows.Count), entry);
        days[to] = target with { Lines = rows.ToArray() };
    });

    public void Save(DateTime date, Day draft, Dictionary<Guid, Scope> scopes)
    {
        draft = draft.WithoutBlankLines();
        var old = Read(date);
        if (draft.Background == old.Background && old.Lines.SequenceEqual(draft.Lines)) return;
        Commit(() => Apply(date, old, draft, scopes));
    }

    private void Apply(DateTime date, Day old, Day draft, Dictionary<Guid, Scope> scopes)
    {
        days[date] = draft with { OriginalCreatedMs = old.OriginalCreatedMs, OriginalModifiedMs = old.OriginalModifiedMs };
        foreach (var previous in old.Lines.Where(x => x.Repeat != Repeat.None))
        {
            var next = draft.Lines.FirstOrDefault(x => x.Id == previous.Id);
            var id = previous.SeriesId;
            var scope = scopes.GetValueOrDefault(previous.Id);
            if (scope == Scope.One)
            {
                if (next == null || next.Repeat == Repeat.None)
                {
                    if (previous.MovedFromSeries == null) skipped.Add((date, id));
                    if (next != null) Detach(date, next);
                }
                continue;
            }
            var start = scope switch {
                Scope.All => DateTime.MinValue, Scope.StopToday => DateTime.Today, _ => date };
            if (date < start)
            {
                var rows = days[date].Lines.ToList();
                rows.RemoveAll(x => x.Id == previous.Id);
                rows.Insert(Math.Min(Array.IndexOf(old.Lines, previous), rows.Count), previous);
                days[date] = days[date] with { Lines = rows.ToArray() };
            }
            bool frequencyChanged = next != null && (previous.Repeat != next.Repeat || previous.Plan != next.Plan);
            bool cadenceChanged = next != null && (previous.Repeat != next.Repeat || previous.Plan.Interval != next.Plan.Interval
                || previous.Plan.Weekdays != next.Plan.Weekdays);
            var anchor = scope == Scope.All ? series.Where(s => s.Template.Id == id).Select(s => s.Start).DefaultIfEmpty(date).Min() : date;
            Entry Update(Entry x) => next == null ? x : x with {
                Title = previous.Title == next.Title ? x.Title : next.Title,
                Ink = previous.Ink == next.Ink ? x.Ink : next.Ink,
                Repeat = frequencyChanged ? next.Repeat : x.Repeat,
                Plan = frequencyChanged ? next.Plan : x.Plan };
            for (int i = series.Count - 1; i >= 0; i--)
            {
                var rule = series[i];
                if (rule.Template.Id != id || rule.End < start) continue;
                series.RemoveAt(i);
                if (next != null && next.Repeat != Repeat.None)
                    series.Insert(i, rule with { Start = rule.Start < start ? start : rule.Start,
                        Anchor = cadenceChanged ? anchor : rule.Anchor, Template = Update(rule.Template) });
                if (rule.Start < start) series.Insert(i, rule with { End = start.AddDays(-1) });
            }
            if (next == null || next.Repeat == Repeat.None)
                skipped.RemoveWhere(pair => pair.Item2 == id && pair.Item1 >= start);
            if (next?.Repeat == Repeat.None) Detach(date, next);
            foreach (var (key, day) in days.ToArray())
            {
                if (key < start || !day.Lines.Any(x => x.SeriesId == id)) continue;
                var lines = day.Lines.Where(x => x.SeriesId != id ||
                    (next != null && next.Repeat != Repeat.None && (x.MovedFromSeries != null || !frequencyChanged ||
                        series.Any(s => s.Template.Id == id && s.Occurs(key)))))
                    .Select(x => x.SeriesId == id ? Update(x) : x).ToArray();
                if (!lines.SequenceEqual(day.Lines)) days[key] = day with { Lines = lines };
            }
        }
        foreach (var row in draft.Lines.Where(x => x.Repeat != Repeat.None))
        {
            if (!old.Lines.Any(x => x.Id == row.Id && x.Repeat != Repeat.None))
            {
                var rule = new Series(date, null, row with { Done = false });
                series.Add(rule);
                if (!rule.Occurs(date)) days[date] = days[date] with { Lines = days[date].Lines.Where(x => x.Id != row.Id).ToArray() };
            }
        }
    }

    private void Detach(DateTime date, Entry task)
    {
        var day = days[date];
        days[date] = day with { Lines = day.Lines.Select(x => x.Id == task.Id
            ? task with { Id = Guid.NewGuid(), MovedFromSeries = null, Plan = new(1) } : x).ToArray() };
    }
}
