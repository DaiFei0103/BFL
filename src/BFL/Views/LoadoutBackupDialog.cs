using System.IO;
using System.Windows;
using System.Windows.Controls;
using BFL.Services;

namespace BFL.Views;

internal static class LoadoutBackupDialog
{
    public static void Show(Window? owner, string dataDirectory, System.Action onRestored)
    {
        var list = LoadoutPresetService.ListBackups();
        if (list.Count == 0)
        {
            MessageBox.Show("暂无备份。每次保存/清空前都会自动备份 preset.txt。", "备份记录",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var win = new Window
        {
            Title = "预设备份与回退",
            Width = 560,
            Height = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
        };
        win.SetResourceReference(Window.BackgroundProperty, "ContentBg");
        var stack = new StackPanel { Margin = new Thickness(18) };
        stack.Children.Add(ArchiveUi.Text("preset.txt 自动备份（保留最近 20 份）", 14, "TextPrimary", bold: true));
        stack.Children.Add(ArchiveUi.Text("选择一份备份恢复，恢复前会再留一份当前快照。", 11.5, "TextSecondary",
            margin: new Thickness(0, 4, 0, 10)));
        var box = new ListBox { Height = 250 };
        box.SetResourceReference(Control.BackgroundProperty, "CardBg");
        box.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        foreach (var f in list)
            box.Items.Add(new ListBoxItem
            {
                Tag = f,
                Content = $"{Path.GetFileName(f)}  ·  {File.GetLastWriteTime(f):yyyy-MM-dd HH:mm:ss}",
            });
        stack.Children.Add(box);
        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        btns.Children.Add(LoadoutUi.ActionButton("恢复选中备份", true, () =>
        {
            if (box.SelectedItem is not ListBoxItem item || item.Tag is not string path) return;
            LoadoutPresetService.RestoreBackup(path, dataDirectory);
            onRestored();
            win.Close();
        }));
        btns.Children.Add(LoadoutUi.ActionButton("关闭", false, () => win.Close()));
        stack.Children.Add(btns);
        win.Content = stack;
        win.ShowDialog();
    }
}
