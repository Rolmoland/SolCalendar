using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Calendar;

public partial class SettingsDialog : Window
{
    private readonly Board board;
    private readonly DesktopSettings initial;
    private readonly Func<DesktopSettings, bool, bool> save;
    private Appearance style;
    private bool loading;
    private readonly int originalMonitor;
    private readonly bool originalStartup;
    internal bool OpenBackups { get; private set; }
    internal bool OpenMigration { get; private set; }

    internal SettingsDialog(Board board, DesktopSettings initial, bool startup, Func<DesktopSettings, bool, bool> save)
    {
        this.board = board;
        this.initial = initial;
        this.save = save;
        style = initial.Style;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        Locked.IsChecked = initial.Locked;
        AutoStart.IsChecked = startup;
        var screens = Forms.Screen.AllScreens;
        foreach (var screen in screens)
        {
            var item = new ComboBoxItem { Content = $"显示器 {Monitor.Items.Count + 1}{(screen.Primary ? "（主屏）" : "")}   {screen.Bounds.Width} × {screen.Bounds.Height}", Tag = screen.DeviceName };
            Monitor.Items.Add(item);
            if (screen.DeviceName == initial.Monitor || (initial.Monitor == null && screen.Primary)) Monitor.SelectedItem = item;
        }
        if (Monitor.SelectedIndex < 0)
        {
            var offline = new ComboBoxItem { Content = "首选屏已断开（暂用主屏）", Tag = initial.Monitor };
            Monitor.Items.Add(offline);
            Monitor.SelectedItem = offline;
        }
        originalMonitor = Monitor.SelectedIndex;
        originalStartup = startup;
        LoadStyle(style, initial.Transparency);
        foreach (var slider in new[] { Glass, Fade, DateSize, TaskSize, Spacing }) slider.ValueChanged += (_, _) => Preview();
        WeekStart.SelectionChanged += (_, _) => Preview();
        Closed += (_, _) => { if (DialogResult != true) board.ApplyLook(initial.Style, initial.Transparency); };
    }

    private void LoadStyle(Appearance look, int glass)
    {
        loading = true;
        style = look;
        Glass.Value = glass;
        Fade.Value = look.Fade;
        DateSize.Value = look.DateSize;
        TaskSize.Value = look.TaskSize;
        Spacing.Value = look.Spacing;
        WeekStart.SelectedIndex = look.Sunday ? 1 : 0;
        loading = false;
        PaintColors();
    }

    private void PaintColors()
    {
        TextChip.Background = new SolidColorBrush(style.Text ?? Colors.White);
        GridChip.Background = new SolidColorBrush(style.Grid ?? Color.FromArgb(46, 255, 255, 255));
        BackChip.Background = new SolidColorBrush(style.Background ?? Color.FromRgb(27, 36, 39));
    }

    private void ChooseColor(object sender, RoutedEventArgs e)
    {
        var chip = sender == TextColor ? TextChip : sender == GridColor ? GridChip : BackChip;
        var c = ((SolidColorBrush)chip.Background).Color;
        using var picker = new Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B) };
        if (picker.ShowDialog() != Forms.DialogResult.OK) return;
        var color = Color.FromRgb(picker.Color.R, picker.Color.G, picker.Color.B);
        style = sender == TextColor ? style with { Text = color } : sender == GridColor ? style with { Grid = color } : style with { Background = color };
        PaintColors();
        Preview();
    }

    private void Preview()
    {
        if (loading) return;
        style = style with { DateSize = (int)DateSize.Value, TaskSize = (int)TaskSize.Value, Spacing = (int)Spacing.Value,
            Fade = (int)Fade.Value, Sunday = WeekStart.SelectedIndex == 1 };
        board.ApplyLook(style, (int)Glass.Value);
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        LoadStyle(new(), 65);
        Preview();
    }

    private void Backups(object sender, RoutedEventArgs e)
    {
        if (style != initial.Style || Glass.Value != initial.Transparency || Locked.IsChecked != initial.Locked ||
            Monitor.SelectedIndex != originalMonitor || AutoStart.IsChecked != originalStartup)
        {
            var action = MessageBox.Show(this, "继续前保存本次设置？", "桌面日历设置", MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (action == MessageBoxResult.Cancel) return;
            if (action == MessageBoxResult.Yes)
            {
                Save(sender, e);
                if (DialogResult == true) SelectTool(sender);
                return;
            }
        }
        SelectTool(sender);
        DialogResult = false;
    }

    private void SelectTool(object sender)
    {
        OpenMigration = sender == Migration;
        OpenBackups = !OpenMigration;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        var settings = initial with { Style = style, Transparency = (int)Glass.Value, Locked = Locked.IsChecked == true,
            Monitor = (string?)((ComboBoxItem)Monitor.SelectedItem).Tag };
        if (save(settings, AutoStart.IsChecked == true)) DialogResult = true;
    }
}
