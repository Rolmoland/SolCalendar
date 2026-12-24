using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Calendar;

public partial class MigrationDialog : Window
{
    private readonly DesktopSettings desktop;
    private readonly Action<Backup> migrate;
    private LegacyImport? preview;

    internal MigrationDialog(DesktopSettings desktop, Action<Backup> migrate)
    {
        InitializeComponent();
        this.desktop = desktop;
        this.migrate = migrate;
    }

    private void Choose(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "原版日历清单 (*.db)|*.db", Title = "选择原版导出的数据库" };
        if (picker.ShowDialog(this) != true) return;
        try { PreviewFile(picker.FileName, Path.Combine(AppContext.BaseDirectory, "Data", "MigrationReports")); }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or IndexOutOfRangeException or ArgumentException)
        {
            MessageBox.Show(this, $"无法完成预解析，请检查源文件格式和报告目录权限。\n{error.Message}", "未迁移", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void PreviewFile(string path, string reports)
    {
        preview = null;
        Apply.IsEnabled = false;
        SourceName.Text = path;
        Counts.Text = Details.Text = Report.Text = "";
        ColorsPanel.Visibility = Report.Visibility = Visibility.Collapsed;
        Bgr.IsChecked = Rgb.IsChecked = false;
        foreach (var panel in new[] { BgrSamples, RgbSamples }) panel.Children.RemoveRange(1, panel.Children.Count - 1);
        var result = LegacyImport.Parse(path);
        Counts.Text = $"可导入 {result.Imported} 条     跳过 {result.Skipped} 条     异常 {result.Issues.Count} 条";
        Details.Text = $"普通任务 {result.Tasks} 项，重复规则 {result.Rules} 条\n历史打卡 {result.Checks} 次，跳过日期 {result.Skips} 次";
        if (result.Detached > 0) Details.Text += $"\n其中 {result.Detached} 次打卡在规则范围外，保留为已完成的普通任务。";
        if (result.Issues.Count > 0)
        {
            Directory.CreateDirectory(reports);
            var report = Path.Combine(reports, $"issues-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
            using var output = File.Open(report, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(output, result.Issues, new JsonSerializerOptions { WriteIndented = true });
            Report.Text = $"异常记录不导入。原始内容及原因已保存到：\n{report}";
            Report.Visibility = Visibility.Visible;
        }
        foreach (var color in result.Backgrounds.Take(7))
        {
            ColorsPanel.Visibility = Visibility.Visible;
            AddChip(RgbSamples, color);
            AddChip(BgrSamples, LegacyImport.Reverse(color));
        }
        preview = result;
        Apply.IsEnabled = result.Imported > 0 && ColorsPanel.Visibility == Visibility.Collapsed;
    }

    private static void AddChip(StackPanel panel, Color color) => panel.Children.Add(new Border {
        Width = 30, Height = 20, Margin = new Thickness(0, 0, 5, 0), Background = new SolidColorBrush(color),
        ToolTip = $"#{color.R:X2}{color.G:X2}{color.B:X2}", BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1)
    });

    private void ColorSelected(object sender, RoutedEventArgs e) => Apply.IsEnabled = preview?.Imported > 0;

    private void Import(object sender, RoutedEventArgs e)
    {
        if (preview == null || !Apply.IsEnabled) return;
        if (MessageBox.Show(this, $"确定用 {Path.GetFileName(SourceName.Text)} 中的 {preview.Imported} 条记录替换全部电脑日程？\n跳过 {preview.Skipped} 条，异常 {preview.Issues.Count} 条。\n\n当前日程将备份到 Data\\Backups。此操作不能直接撤销。",
            "确认覆盖电脑日程", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!Program.TryWrite(() => migrate(preview.Prepare(desktop, Bgr.IsChecked == true)))) return;
        MessageBox.Show(this, "电脑日程已替换，原版文件未修改。", "迁移完成");
        Close();
    }

    private void Cancel(object sender, RoutedEventArgs e) => Close();
}
