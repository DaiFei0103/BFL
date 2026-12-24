using System.Windows.Controls;

namespace BFL.Views;

public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        VersionText.Text = $"版本 {App.Version}";
    }
}
