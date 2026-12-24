using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace BFL.Views;

public partial class AppearancePage : UserControl
{
    private readonly Dictionary<string, TextBox> _hexInputs = new();
    private readonly Dictionary<string, Border> _swatches = new();

    public AppearancePage()
    {
        InitializeComponent();
        BuildPresets();
        BuildColorRows();
    }

    private void BuildPresets()
    {
        PresetPanel.Children.Clear();
        foreach (var (name, palette) in ThemeService.Presets)
        {
            var card = new Border
            {
                Width = 168,
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(10),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D5DAE3")),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
            };

            var stack = new StackPanel();
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var key in new[] { "RailBg", "ContentBg", "Accent" })
            {
                chips.Children.Add(new Border
                {
                    Width = 26,
                    Height = 16,
                    Margin = new Thickness(0, 0, 4, 0),
                    CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette[key])),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D5DAE3")),
                    BorderThickness = new Thickness(0.5),
                });
            }
            stack.Children.Add(chips);
            stack.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1D2430")),
            });
            card.Child = stack;
            card.MouseLeftButtonUp += (_, _) =>
            {
                ThemeService.ApplyPreset(name);
                RefreshValues();
            };
            PresetPanel.Children.Add(card);
        }
    }

    private void BuildColorRows()
    {
        ColorRows.Children.Clear();
        _hexInputs.Clear();
        _swatches.Clear();
        var groups = ThemeService.Items.GroupBy(i => i.Group);
        foreach (var group in groups)
        {
            ColorRows.Children.Add(new TextBlock
            {
                Text = group.Key,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6B7280")),
                Margin = new Thickness(0, 4, 0, 8),
            });

            foreach (var item in group)
            {
                var swatch = new Border
                {
                    Width = 38,
                    Height = 22,
                    CornerRadius = new CornerRadius(4),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D5DAE3")),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Tag = item.Key,
                };
                swatch.MouseLeftButtonUp += Swatch_Click;
                _swatches[item.Key] = swatch;

                var hex = new TextBox
                {
                    Width = 96,
                    Height = 26,
                    FontSize = 12,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(6, 0, 6, 0),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D5DAE3")),
                    Tag = item.Key,
                };
                hex.TextChanged += Hex_TextChanged;
                _hexInputs[item.Key] = hex;

                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                Grid.SetColumn(swatch, 1);
                Grid.SetColumn(hex, 3);
                row.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1D2430")),
                });
                row.Children.Add(swatch);
                row.Children.Add(hex);
                ColorRows.Children.Add(row);
            }
        }
        RefreshValues();
    }

    private void RefreshValues()
    {
        foreach (var (key, hex) in ThemeService.CurrentColors)
        {
            if (_hexInputs.TryGetValue(key, out var box) && box.Text != hex)
            {
                box.Text = hex;
            }
            if (_swatches.TryGetValue(key, out var swatch))
            {
                swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            }
        }
    }

    private void Hex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox { Tag: string key } box && ThemeService.IsValidHex(box.Text))
        {
            ThemeService.Set(key, box.Text);
            if (_swatches.TryGetValue(key, out var swatch))
            {
                swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(box.Text));
            }
        }
    }

    private void Swatch_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: string key } swatch)
        {
            var dialog = new ColorPickerDialog(ThemeService.CurrentColors[key])
            {
                Owner = Window.GetWindow(this),
            };
            if (dialog.ShowDialog() == true && dialog.SelectedHex is not null)
            {
                ThemeService.Set(key, dialog.SelectedHex);
                RefreshValues();
            }
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        ThemeService.Reset();
        RefreshValues();
    }
}
