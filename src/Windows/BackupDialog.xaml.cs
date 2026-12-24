using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Calendar;

public partial class BackupDialog : Window
{
    private readonly Backups archives;
    private readonly Func<Backup> snapshot;
    private readonly Func<Backup, bool> restore;
    private Backup? selected;
    private Planner.State? preview;
    private const string Filter = "日历备份 (*.json)|*.json";

    internal BackupDialog(Backups archives, Func<Backup> snapshot, bool pending, Func<Backup, bool> restore)
    {
        InitializeComponent();
        this.archives = archives;
        this.snapshot = snapshot;
        this.restore = restore;
        Pending.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        ClearPreview();
        Summary.Text = "暂无本地备份";
        if (!Directory.Exists(archives.Folder)) return;
        TryFile(() =>
        {
            foreach (var file in new DirectoryInfo(archives.Folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                string label = file.Name.StartsWith("daily-") ? "每日备份" : file.Name.StartsWith("restore-") ? "覆盖前备份" : file.Name;
                Files.Items.Add(new ComboBoxItem { Content = $"{file.LastWriteTime:yyyy-MM-dd HH:mm:ss}   {label}", Tag = file.FullName });
            }
            if (Files.Items.Count > 0) Files.SelectedIndex = 0;
        });
    }

    private void TryFile(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (IsLoaded) MessageBox.Show(this, error.Message, "备份操作失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            else Summary.Text = error.Message;
        }
    }

    private void ClearPreview()
    {
        selected = null;
        preview = null;
        Recorded.Items.Clear();
        Rows.Children.Clear();
        Browse.IsEnabled = Replace.IsEnabled = Copy.IsEnabled = false;
    }

    private void Import(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Filter, Title = "选择要查看或恢复的备份" };
        if (dialog.ShowDialog(this) != true) return;
        var option = new ComboBoxItem { Content = dialog.SafeFileName, Tag = dialog.FileName };
        Files.Items.Insert(0, option);
        Files.SelectedItem = option;
    }

    private void SelectBackup(object sender, SelectionChangedEventArgs e)
    {
        if (Files.SelectedItem is not ComboBoxItem { Tag: string path }) return;
        ClearPreview();
        Summary.Text = "无法读取此备份";
        TryFile(() =>
        {
            var backup = Backup.Read(path);
            preview = backup.ToState();
            selected = backup;
            Summary.Text = $"{backup.Created.LocalDateTime:yyyy-MM-dd HH:mm}  ·  {backup.Days.Length} 个记录日  ·  {backup.Rules.Length} 段重复规则";
            Browse.IsEnabled = Replace.IsEnabled = Copy.IsEnabled = true;
            var dates = preview.Days.Keys.Concat(preview.Rules.Select(r => r.Start)).Concat(preview.Skipped.Select(s => s.Item1))
                .Distinct().Order().ToArray();
            Recorded.Items.Add(new ComboBoxItem { Content = "跳至有记录的日期" });
            foreach (var day in dates) Recorded.Items.Add(new ComboBoxItem { Content = day.ToString("yyyy-MM-dd"), Tag = day });
            Recorded.SelectedIndex = 0;
            DayPicker.SelectedDate = dates.Length == 0 ? DateTime.Today : dates.MinBy(d => Math.Abs((d - DateTime.Today).Days));
            ShowDay();
        });
    }

    private void SelectDay(object sender, SelectionChangedEventArgs e)
    {
        if (Recorded.SelectedItem is ComboBoxItem { Tag: DateTime day }) DayPicker.SelectedDate = day;
    }

    private void ChangeDate(object sender, SelectionChangedEventArgs e)
    {
        Recorded.SelectedIndex = Recorded.Items.Count > 0 ? 0 : -1;
        ShowDay();
    }

    private void ShowDay()
    {
        Rows.Children.Clear();
        if (preview == null || DayPicker.SelectedDate is not DateTime date) return;
        var day = Planner.Read(preview, date);
        if (day.Lines.Length == 0) Rows.Children.Add(new TextBlock { Text = "当天没有任务" });
        foreach (var task in day.Lines)
            Rows.Children.Add(new TextBlock { Text = (task.Repeat == Repeat.None ? "" : "↻ ") + task.Title,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 4), Foreground = task.Foreground(true),
                TextDecorations = task.Done ? TextDecorations.Strikethrough : null });
    }

    private void Export(object sender, RoutedEventArgs e)
    {
        try { SaveFile(snapshot(), "Calendar"); }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            MessageBox.Show(this, error.Message, "读取日程失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private void SaveCopy(object sender, RoutedEventArgs e) => SaveFile(selected!, "Calendar-Copy");

    private void SaveFile(Backup backup, string name)
    {
        var dialog = new SaveFileDialog { Filter = Filter, DefaultExt = ".json", FileName = $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}.json" };
        if (dialog.ShowDialog(this) != true) return;
        TryFile(() =>
        {
            if (string.Equals(Path.GetDirectoryName(dialog.FileName), archives.Folder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择自动备份目录以外的位置保存独立文件。");
            backup.Export(dialog.FileName);
            MessageBox.Show(this, $"已保存到 {dialog.FileName}", "备份完成");
        });
    }

    private void Overwrite(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        if (MessageBox.Show(this, $"用 {selected.Created.LocalDateTime:yyyy-MM-dd HH:mm:ss} 的备份覆盖电脑日程和外观设置？\n\n电脑会先备份当前数据。手机将在同步功能接入后等待确认覆盖。",
            "确认覆盖双端", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        if (!restore(selected)) return;
        MessageBox.Show(this, "电脑已恢复。当前状态为“等待手机恢复”。", "恢复完成");
        DialogResult = true;
    }
}
