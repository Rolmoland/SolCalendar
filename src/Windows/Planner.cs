using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Calendar;

internal enum Repeat { None, Daily, Weekly, Monthly, Yearly }
internal enum Scope { One, Future, All }

internal record Entry(string Title, bool Done = false, Color? Ink = null, Repeat Repeat = Repeat.None)
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? MovedFromSeries { get; init; }
    public Guid SeriesId => MovedFromSeries ?? Id;
    public bool Blank => string.IsNullOrWhiteSpace(Title);
    public Brush Foreground(bool paper) => Done ? (paper ? Brushes.Gray : Brushes.DarkGray)
        : Ink is Color color ? new SolidColorBrush(color) : paper ? Brushes.Black : Brushes.White;
}

internal record Day(Entry[] Lines, Color? Background = null);

internal sealed class Planner
{
    internal record Series(DateTime Start, DateTime? End, Entry Template)
    {
        public bool Occurs(DateTime day)
        {
            if (day < Start || day > End) return false;
            return Template.Repeat switch
            {
                Repeat.Daily => true,
                Repeat.Weekly => day.DayOfWeek == Start.DayOfWeek,
                Repeat.Monthly => day.Day == Math.Min(Start.Day, DateTime.DaysInMonth(day.Year, day.Month)),
                Repeat.Yearly => day == Start.AddYears(day.Year - Start.Year),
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
    }

    public Day Read(DateTime date)
    {
        var day = days.GetValueOrDefault(date) ?? new Day([]);
        var lines = day.Lines.SkipWhile(line => line.Blank).ToList();
        foreach (var rule in series)
        {
            var task = rule.Template;
            if (rule.Occurs(date) && !skipped.Contains((date, task.Id)) && lines.All(x => x.Id != task.Id))
                lines.Add(task);
        }
        return day with { Lines = lines.ToArray() };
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
        if (from != to && entry.Repeat != Repeat.None)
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
        if (draft.Lines.Length > 0 && draft.Lines[0].Blank)
            draft = draft with { Lines = draft.Lines.SkipWhile(line => line.Blank).ToArray() };
        var old = Read(date);
        if (draft.Background == old.Background && old.Lines.SequenceEqual(draft.Lines)) return;
        Commit(() => Apply(date, old, draft, scopes));
    }

    private void Apply(DateTime date, Day old, Day draft, Dictionary<Guid, Scope> scopes)
    {
        foreach (var previous in old.Lines.Where(x => x.Repeat != Repeat.None))
        {
            var next = draft.Lines.FirstOrDefault(x => x.Id == previous.Id && !x.Blank);
            if (next == null) skipped.Add((date, previous.Id));
            if (!scopes.TryGetValue(previous.Id, out var scope) || scope == Scope.One) continue;
            var id = previous.SeriesId;
            bool frequencyChanged = next != null && previous.Repeat != next.Repeat;
            Entry Update(Entry x) => next == null ? x : x with {
                Title = previous.Title == next.Title ? x.Title : next.Title,
                Ink = previous.Ink == next.Ink ? x.Ink : next.Ink,
                Repeat = frequencyChanged ? next.Repeat : x.Repeat };
            foreach (var rule in series.Where(s => s.Template.Id == id).ToArray())
            {
                if (scope == Scope.Future && rule.End < date) continue;
                series.Remove(rule);
                if (scope == Scope.Future && rule.Start < date)
                    series.Add(rule with { End = date.AddDays(-1) });
                if (next == null || next.Repeat == Repeat.None) continue;
                var start = scope == Scope.Future && rule.Start < date ? date : rule.Start;
                series.Add(new Series(start, rule.End, Update(rule.Template)));
            }
            foreach (var (key, day) in days.ToArray())
            {
                if (scope == Scope.Future && key < date) continue;
                var lines = day.Lines.Where(x => x.SeriesId != id ||
                    (next != null && (x.MovedFromSeries != null || !frequencyChanged || series.Any(s => s.Template.Id == id && s.Occurs(key)))))
                    .Select(x => x.SeriesId == id ? Update(x) : x).ToArray();
                days[key] = day with { Lines = lines };
            }
            draft = draft with { Lines = draft.Lines.Where(x => x.SeriesId != id || next != null || x.Blank)
                .Select(x => x.SeriesId == id && x.Id != previous.Id ? Update(x) : x).ToArray() };
        }
        foreach (var row in draft.Lines.Where(x => x.Repeat != Repeat.None && !x.Blank))
            if (!old.Lines.Any(x => x.Id == row.Id && x.Repeat != Repeat.None))
                series.Add(new Series(date, null, row with { Done = false }));
        days[date] = draft;
    }
}
