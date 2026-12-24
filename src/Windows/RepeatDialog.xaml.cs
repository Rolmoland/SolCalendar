using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Calendar;

public partial class RepeatDialog : Window
{
    internal Entry Result { get; private set; }

    internal RepeatDialog(Entry task, DateTime date, DateTime anchor)
    {
        InitializeComponent();
        Result = task;
        TaskName.Text = task.Title;
        Frequency.SelectedIndex = (int)task.Repeat;
        Step.Text = task.Plan.Interval.ToString();
        Limited.IsChecked = task.Plan.Until != null;
        Until.SelectedDate = task.Plan.Until;
        Until.DisplayDate = task.Plan.Until ?? date;
        int mask = task.Plan.Weekdays == 0 ? Schedule.Bit(anchor) : task.Plan.Weekdays;
        for (int i = 0; i < 7; i++)
        {
            int bit = 1 << ((i + 1) % 7);
            var day = new ToggleButton { Content = "一二三四五六日"[i], Tag = bit, Height = 32,
                Margin = new Thickness(2), IsChecked = (mask & bit) != 0 };
            day.Click += (_, _) => Refresh();
            Week.Children.Add(day);
        }
        Frequency.SelectionChanged += (_, _) => Refresh();
        Step.TextChanged += (_, _) => Refresh();
        Until.SelectedDateChanged += (_, _) => Refresh();
        Limited.Click += (_, _) => Refresh();
        Apply.Click += (_, _) => { Apply.Focus(); Refresh(); if (Apply.IsEnabled) DialogResult = true; };
        Refresh();

        void Refresh()
        {
            var kind = (Repeat)Frequency.SelectedIndex;
            bool adjustable = kind is Repeat.Daily or Repeat.Weekly;
            Period.Visibility = adjustable ? Visibility.Visible : Visibility.Collapsed;
            Unit.Text = kind == Repeat.Daily ? "天" : "周";
            Week.Visibility = kind == Repeat.Weekly ? Visibility.Visible : Visibility.Collapsed;
            Limit.Visibility = Preview.Visibility = kind == Repeat.None ? Visibility.Collapsed : Visibility.Visible;
            Apply.IsEnabled = false;
            Preview.Foreground = Brushes.Firebrick;
            int interval = 1;
            if (adjustable && (!int.TryParse(Step.Text, out interval) || interval < 1))
            { Preview.Text = "间隔须为正整数"; return; }
            int bits = kind == Repeat.Weekly ? Week.Children.Cast<ToggleButton>()
                .Where(b => b.IsChecked == true).Sum(b => (int)b.Tag) : 0;
            if (kind == Repeat.Weekly && bits == 0) { Preview.Text = "请至少选择一个星期"; return; }
            DateTime? end = null;
            if (kind != Repeat.None && Limited.IsChecked == true)
            {
                end = Until.SelectedDate;
                if (end == null || end < date && end != task.Plan.Until)
                { Preview.Text = $"请选择不早于 {date:yyyy-MM-dd} 的截止日期"; return; }
            }
            if (kind == task.Repeat && task.Plan.Weekdays == 0 && bits == Schedule.Bit(anchor)) bits = 0;
            var plan = new Schedule(interval, bits, end);
            Result = task with { Repeat = kind, Plan = plan };
            Apply.IsEnabled = true;
            if (kind == Repeat.None) return;
            bool same = kind == task.Repeat && plan with { Until = task.Plan.Until } == task.Plan;
            var rule = new Planner.Series(date, null, Result) { Anchor = same ? anchor : date };
            var dates = Enumerable.Range(0, Math.Min(1462, (DateTime.MaxValue - date).Days + 1))
                .Select(i => date.AddDays(i)).Where(rule.Occurs).Take(3).Select(d => d.ToString("yyyy-MM-dd")).ToArray();
            Preview.Foreground = Brushes.Teal;
            Preview.Text = dates.Length == 0 ? "未来四年内无匹配日期" : "从当天起预览：\n" + string.Join("  ", dates);
            if (dates.Length == 0 && task.Repeat == Repeat.None && end != null && (end.Value - date).Days < 1462)
            { Apply.IsEnabled = false; Preview.Foreground = Brushes.Firebrick; Preview.Text = "截止日期前没有匹配的任务日期"; }
        }
    }
}
