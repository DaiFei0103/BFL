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
        _updating = true;
        var color = (Color)ColorConverter.ConvertFromString(initialHex);
        RedSlider.Value = color.R;
        GreenSlider.Value = color.G;
        BlueSlider.Value = color.B;
        HexBox.Text = initialHex.ToUpperInvariant();
        UpdatePreview(color);
        _updating = false;
    }

    private void UpdatePreview(Color color)
    {
        Preview.Background = new SolidColorBrush(color);
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating)
        {
            return;
        }
        var color = Color.FromRgb((byte)RedSlider.Value, (byte)GreenSlider.Value, (byte)BlueSlider.Value);
        _updating = true;
        HexBox.Text = "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
        _updating = false;
        UpdatePreview(color);
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating || !ThemeService.IsValidHex(HexBox.Text))
        {
            return;
        }
        var color = (Color)ColorConverter.ConvertFromString(HexBox.Text);
        _updating = true;
        RedSlider.Value = color.R;
        GreenSlider.Value = color.G;
        BlueSlider.Value = color.B;
        _updating = false;
        UpdatePreview(color);
    }

    private void Eyedropper_Click(object sender, RoutedEventArgs e)
    {
        var picked = EyedropperOverlay.Pick();
        if (picked is null)
        {
            return;
        }
        var color = (Color)ColorConverter.ConvertFromString(picked);
        _updating = true;
        HexBox.Text = picked;
        RedSlider.Value = color.R;
        GreenSlider.Value = color.G;
        BlueSlider.Value = color.B;
        _updating = false;
        UpdatePreview(color);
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
