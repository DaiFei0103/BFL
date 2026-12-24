using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BFL.Views;

public partial class ColorPickerDialog : Window
{
    private bool _updating;

    public string? SelectedHex { get; private set; }

    public ColorPickerDialog(string initialHex)
    {
        InitializeComponent();
        var color = ThemeService.ColorFromHex(initialHex);
        Preview.Background = new SolidColorBrush(color);
        ApplyColor(color, updateHex: true, updateSliders: true);
    }

    private void ApplyColor(Color color, bool updateHex, bool updateSliders)
    {
        _updating = true;
        try
        {
            if (updateSliders)
            {
                RedSlider.Value = color.R;
                GreenSlider.Value = color.G;
                BlueSlider.Value = color.B;
            }
            if (updateHex)
            {
                HexBox.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            }
            if (Preview.Background is SolidColorBrush brush)
            {
                brush.Color = color;
            }
            else
            {
                Preview.Background = new SolidColorBrush(color);
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating)
        {
            ApplyColor(Color.FromRgb((byte)RedSlider.Value, (byte)GreenSlider.Value, (byte)BlueSlider.Value),
                updateHex: true, updateSliders: false);
        }
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_updating && ThemeService.IsValidHex(HexBox.Text))
        {
            ApplyColor(ThemeService.ColorFromHex(HexBox.Text), updateHex: false, updateSliders: true);
        }
    }

    private void Eyedropper_Click(object sender, RoutedEventArgs e)
    {
        var picked = EyedropperOverlay.Pick();
        if (picked is not null)
        {
            ApplyColor(ThemeService.ColorFromHex(picked), updateHex: true, updateSliders: true);
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!ThemeService.IsValidHex(HexBox.Text))
        {
            return;
        }
        SelectedHex = HexBox.Text.ToUpperInvariant();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
