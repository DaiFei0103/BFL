using System.Windows;

namespace BFL.Views;

public partial class TextInputDialog : Window
{
    public string Value { get; private set; } = string.Empty;

    public TextInputDialog(string prompt, string initial = "")
    {
        InitializeComponent();
        PromptText.Text = prompt;
        ValueBox.Text = initial;
        ValueBox.SelectAll();
        ValueBox.Focus();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var value = ValueBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            ErrorText.Text = "名称不能为空。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Value = value;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
