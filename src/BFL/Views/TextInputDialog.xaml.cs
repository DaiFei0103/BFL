using System.Windows;

namespace BFL.Views;

public partial class TextInputDialog : Window
{
    public string Value { get; private set; } = string.Empty;

    /// <summary>返回错误消息表示校验不通过（内联显示、不关闭弹窗）；返回 null 表示通过。</summary>
    public Func<string, string?>? Validator { get; set; }

    public TextInputDialog(string prompt, string initial = "")
    {
        InitializeComponent();
        PromptText.Text = prompt;
        ValueBox.Text = initial;
        ValueBox.SelectAll();
        ValueBox.Focus();
        ValueBox.TextChanged += (_, _) => ErrorText.Visibility = Visibility.Collapsed;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var value = ValueBox.Text.Trim();
        var error = string.IsNullOrWhiteSpace(value) ? "名称不能为空。" : Validator?.Invoke(value);
        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.TextWrapping = System.Windows.TextWrapping.Wrap;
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
