using System.Windows.Controls;

namespace BFL.Views;

public partial class PlaceholderPage : UserControl
{
    public PlaceholderPage(string module, string section)
    {
        InitializeComponent();
        TitleText.Text = section;
        SubtitleText.Text = $"{module} / {section}";
        HintText.Text = "排版占位页，功能尚未实现。";
    }
}
