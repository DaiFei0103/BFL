using System.IO;
using System.Windows;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

public sealed record BackupEntry(ModPackage Package, string Directory, string Label);

public partial class BackupRestoreDialog : Window
{
    private readonly List<BackupEntry> _entries;

    public BackupRestoreDialog(IEnumerable<ModPackage> packages)
    {
        InitializeComponent();
        _entries = [];
        foreach (var package in packages)
        {
            if (string.IsNullOrWhiteSpace(package.BackupDirectory) || !Directory.Exists(package.BackupDirectory))
            {
                continue;
            }
            var dir = Path.GetFileName(package.BackupDirectory);
            var label = $"{package.Name}  ·  {dir}";
            _entries.Add(new BackupEntry(package, package.BackupDirectory, label));
        }
        BackupList.ItemsSource = _entries;
        BackupList.DisplayMemberPath = nameof(BackupEntry.Label);
        if (_entries.Count > 0)
        {
            BackupList.SelectedIndex = 0;
        }
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (BackupList.SelectedItem is not BackupEntry entry)
        {
            ShowError("请先选择一份备份。");
            return;
        }
        var result = ModDeploymentService.RestoreFromBackup(entry.Package, entry.Directory);
        if (!result.Success)
        {
            ShowError(result.Message);
            return;
        }
        DialogResult = true;
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
