using System.Reflection;
using System.Windows.Controls;

namespace BFL.Views;

public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"版本 {(version?.Major ?? 0)}.{(version?.Minor ?? 0)}";
    }
}
