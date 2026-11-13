using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Sika.App.Windows;

/// <summary>A colour picker (WPF has none): a swatch button that opens a palette with a hex field.
/// Value is "#AARRGGBB" (the format settings.json uses).</summary>
public sealed class ColorField : StackPanel
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(ColorField),
        new FrameworkPropertyMetadata("#FFFFFFFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorField)d).Sync()));

    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    private static readonly string[] Palette =
    [
        "#FFFFFFFF", "#FFD9D9D9", "#FF9E9E9E", "#FF424242", "#FF000000", "#FFFFD54F",
        "#FFFFB74D", "#FFFF8A80", "#FFF48FB1", "#FFCE93D8", "#FF9FA8DA", "#FF81D4FA",
        "#FF80DEEA", "#FFA5D6A7", "#FFE6EE9C", "#FF1E88E5", "#FF8E24AA", "#FFE53935",
    ];

    private readonly Border _swatch = new() { Width = 40, Height = 22, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
    private readonly TextBox _hex = new() { Width = 110, Margin = new Thickness(8, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Popup _popup = new() { StaysOpen = false, Placement = PlacementMode.Bottom, AllowsTransparency = true };

    public ColorField()
    {
        Orientation = Orientation.Horizontal;
        var button = new Button { Content = _swatch, Padding = new Thickness(4), ToolTip = "Choose a colour" };
        button.Click += (_, _) => _popup.IsOpen = true;
        _swatch.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
        Children.Add(button);
        Children.Add(_hex);
        _hex.LostFocus += (_, _) => Commit();
        _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };

        var grid = new UniformGrid { Columns = 6, Margin = new Thickness(8) };
        foreach (var hex in Palette)
        {
            var c = AppSettings.ParseColor(hex, Colors.White);
            var b = new Button
            {
                Width = 28, Height = 28, Margin = new Thickness(2), Padding = new Thickness(0), ToolTip = hex[3..],
                Content = new Border { Background = new SolidColorBrush(c), Width = 22, Height = 22, CornerRadius = new CornerRadius(3) },
            };
            b.Click += (_, _) => { Value = hex; _popup.IsOpen = false; };
            grid.Children.Add(b);
        }
        var border = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = grid, Padding = new Thickness(2) };
        border.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
        border.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlDarkBrushKey);
        _popup.Child = border;
        _popup.PlacementTarget = button;
        Children.Add(_popup);
        Sync();
    }

    private void Sync()
    {
        var c = AppSettings.ParseColor(Value, Colors.White);
        _swatch.Background = new SolidColorBrush(c);
        if (!_hex.IsKeyboardFocused) _hex.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    private void Commit()
    {
        var t = _hex.Text.Trim();
        if (!t.StartsWith('#')) t = "#" + t;
        if (t.Length == 7) t = "#FF" + t[1..];
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(t);
            Value = AppSettings.ToHex(c);
        }
        catch (FormatException) { }
        Sync();
    }
}
