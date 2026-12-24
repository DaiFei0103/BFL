using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace BFL.Views;

public partial class AppearancePage : UserControl
{
    private readonly Dictionary<string, TextBox> _hexInputs = new();
    private readonly Dictionary<string, Border> _swatches = new();
    private readonly Dictionary<string, Border> _presetCards = new();
    private bool _updating;

    public AppearancePage()
    {
        InitializeComponent();
        BuildPresets();
        BuildColorRows();
        ThemeService.Changed += RefreshValues;
        Unloaded += (_, _) => ThemeService.Changed -= RefreshValues;
        RefreshValues();
    }

    private void BuildPresets()
    {
        PresetPanel.Children.Clear();
        _presetCards.Clear();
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
                Tag = name,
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
            card.MouseLeftButtonUp += (_, _) => ThemeService.ApplyPreset(name);
            _presetCards[name] = card;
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
    }

    private void RefreshValues()
    {
        _updating = true;
        try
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

            foreach (var (name, card) in _presetCards)
            {
                var active = ThemeService.Presets.TryGetValue(name, out var p)
                    && p.All(kv => ThemeService.CurrentColors.TryGetValue(kv.Key, out var v) && v == kv.Value);
                card.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                    active ? ThemeService.CurrentColors["Accent"] : "#D5DAE3"));
                card.BorderThickness = new Thickness(active ? 2 : 1);
            }

            GlassToggle.IsChecked = ThemeService.GlassEnabled;
            RailOpacitySlider.Value = ThemeService.RailOpacity;
            TopOpacitySlider.Value = ThemeService.TopOpacity;
            ContentOpacitySlider.Value = ThemeService.ContentOpacity;
            ClaritySlider.Value = ThemeService.Clarity;
            RailOpacityLabel.Text = $"A 区不透明度 {ThemeService.RailOpacity}%";
            TopOpacityLabel.Text = $"B 区不透明度 {ThemeService.TopOpacity}%";
            ContentOpacityLabel.Text = $"C 区不透明度 {ThemeService.ContentOpacity}%";
            ClarityLabel.Text = $"背景清晰度 {ThemeService.Clarity}%";
            ImageNameText.Text = ThemeService.HasBackgroundImage
                ? Path.GetFileName(ThemeService.BackgroundImage)
                : "未设置背景图片";
            ClarityRow.IsEnabled = ThemeService.HasBackgroundImage;
        }
        finally
        {
            _updating = false;
        }
    }

    private void Hex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating || sender is not TextBox { Tag: string key } box || !ThemeService.IsValidHex(box.Text))
        {
            return;
        }
        ThemeService.Set(key, box.Text);
    }

    private void Swatch_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: string key })
        {
            var dialog = new ColorPickerDialog(ThemeService.CurrentColors[key])
            {
                Owner = Window.GetWindow(this),
            };
            if (dialog.ShowDialog() == true && dialog.SelectedHex is not null)
            {
                ThemeService.Set(key, dialog.SelectedHex);
            }
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e) => ThemeService.Reset();

    private void GlassToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_updating)
        {
            ThemeService.SetGlass(GlassToggle.IsChecked == true);
        }
    }

    private void RailOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating)
        {
            ThemeService.SetOpacity("Rail", (int)RailOpacitySlider.Value);
        }
    }

    private void TopOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating)
        {
            ThemeService.SetOpacity("Top", (int)TopOpacitySlider.Value);
        }
    }

    private void ContentOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating)
        {
            ThemeService.SetOpacity("Content", (int)ContentOpacitySlider.Value);
        }
    }

    private void ClaritySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating)
        {
            ThemeService.SetClarity((int)ClaritySlider.Value);
        }
    }

    private void PickImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 BFL 背景图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.webp|所有文件|*.*",
            RestoreDirectory = true,
        };
        if (dialog.ShowDialog() == true)
        {
            if (!ThemeService.SetBackgroundImage(dialog.FileName))
            {
                MessageBox.Show("背景图片读取失败，请换一张图片。", "BFL", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void RemoveImage_Click(object sender, RoutedEventArgs e) => ThemeService.ClearBackgroundImage();
}
