using System.IO;
using System.Windows;
using BFL.Models;

namespace BFL.Views;

public partial class ModEditorDialog : Window
{
    private readonly ModPackage _package;

    public ModEditorDialog(ModPackage package)
    {
        InitializeComponent();
        _package = package;
        NameBox.Text = package.Name;
        VersionBox.Text = package.Version;
        AuthorBox.Text = package.Author;
        SourceBox.Text = package.SourcePath;
        TargetBox.Text = package.TargetDirectory;
        DescBox.Text = package.Description;
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var folder = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择模组来源文件夹（只读）",
            UseDescriptionForTitle = true,
        };
        if (folder.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            SourceBox.Text = folder.SelectedPath;
            return;
        }
        var file = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择模组来源文件（只读）",
            Filter = "所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (file.ShowDialog() == true)
        {
            SourceBox.Text = file.FileName;
        }
    }

    private void BrowseTarget_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择模组部署目标目录",
            UseDescriptionForTitle = true,
        };
        if (!string.IsNullOrWhiteSpace(TargetBox.Text) && Directory.Exists(TargetBox.Text))
        {
            dialog.InitialDirectory = TargetBox.Text;
        }
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            TargetBox.Text = dialog.SelectedPath;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var source = SourceBox.Text.Trim();
        var target = TargetBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(target))
        {
            ErrorText.Text = "模组名称与目标目录不能为空。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        if (!File.Exists(source) && !Directory.Exists(source))
        {
            ErrorText.Text = "来源文件或文件夹不存在，请重新选择。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        _package.Name = name;
        _package.Version = VersionBox.Text.Trim();
        _package.Author = AuthorBox.Text.Trim();
        _package.SourcePath = source;
        _package.TargetDirectory = target;
        _package.Description = DescBox.Text.Trim();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
