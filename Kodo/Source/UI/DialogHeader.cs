// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Kodo.Models;
using System;

namespace Kodo;

internal static class DialogHeader
{
    private static readonly IBrush DisabledButtonBrush = Brush.Parse(KodoDesignTokens.Button);

    public static Grid Create(IBrush badge, IBrush title, IBrush icon, string svg, string titleText,
        double tile = 36, double glyph = 20, double titleFontSize = 17)
    {
        var headerTitle = new TextBlock
        {
            Text = titleText,
            FontSize = titleFontSize,
            FontWeight = FontWeight.SemiBold,
            Foreground = title,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 12,
        };
        header.Children.Add(CreateBadge(badge, icon, svg, tile, glyph));
        Grid.SetColumn(headerTitle, 1);
        header.Children.Add(headerTitle);
        return header;
    }

    public static Border CreateBadge(IBrush badge, IBrush icon, string svg, double tile = 36, double glyph = 20)
    {
        var iconColor = (icon as ISolidColorBrush)?.Color ?? Color.Parse("#FFFFFF");
        var badgeBorder = new Border
        {
            Width = tile,
            Height = tile,
            CornerRadius = KodoDesignTokens.ControlRadius,
            Background = badge,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = BuildImage(svg, iconColor, glyph),
        };
        badgeBorder.Bind(Border.BoxShadowProperty, new Binding(nameof(Border.Background))
        {
            Source = badgeBorder,
            Converter = DepthShadowConverter.Instance,
        });
        return badgeBorder;
    }

    public static Control WithDepth(Button button)
    {
        button.Classes.Add("depth");
        var inset = button.Margin;
        button.Margin = default;
        var depth = new Border
        {
            Background = Brushes.Transparent,
            Margin = inset,
            HorizontalAlignment = button.HorizontalAlignment,
            VerticalAlignment = button.VerticalAlignment,
            Child = button,
        };
        depth.Bind(Border.CornerRadiusProperty, new Binding(nameof(Button.CornerRadius))
        {
            Source = button,
        });
        void SyncDepthShadow()
        {
            var surface = button.IsEffectivelyEnabled ? button.Background : DisabledButtonBrush;
            depth.BoxShadow = BoxShadows.Parse($"0 3 0 0 {Hex(DepthColor(surface))}, 0 4 12 0 #70000000");
        }

        button.PropertyChanged += (_, e) =>
        {
            if (e.Property == Button.BackgroundProperty ||
                e.Property == InputElement.IsEnabledProperty ||
                e.Property == InputElement.IsEffectivelyEnabledProperty)
            {
                SyncDepthShadow();
            }
        };
        SyncDepthShadow();
        return depth;
    }

    internal static Color DepthColor(IBrush? brush)
    {
        var color = (brush as ISolidColorBrush)?.Color ?? Color.Parse("#16151C");
        return Color.FromRgb(
            (byte)Math.Round(color.R * 0.45),
            (byte)Math.Round(color.G * 0.45),
            (byte)Math.Round(color.B * 0.45));
    }

    internal static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static Border CreateDivider(IBrush borderBrush, Thickness? margin = null) =>
        new Border
        {
            Height = 1,
            Background = borderBrush,
            Opacity = 0.9,
            Margin = margin ?? new Thickness(0, 4),
        };

    public static Border CreateSurface(Control content, IBrush card, IBrush border, Thickness padding, Thickness margin, bool clip = false) =>
        new Border
        {
            Background = card,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = KodoDesignTokens.CardRadius,
            Padding = padding,
            Margin = margin,
            ClipToBounds = clip,
            Child = content,
        };

    private static Avalonia.Svg.Skia.SvgSource LoadTinted(string svg, Color color)
    {
        var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        var tinted = svg.Replace("currentColor", hex, StringComparison.Ordinal);
        return Avalonia.Svg.Skia.SvgSource.LoadFromSvg(tinted)!;
    }

    private static Image BuildImage(string svg, Color color, double size) =>
        new Image
        {
            Source = new Avalonia.Svg.Skia.SvgImage { Source = LoadTinted(svg, color) },
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
}

internal static class DialogPalette
{
    public static readonly Color Surface = Color.Parse("#1E1E1E");
    public static readonly Color SurfaceDeep = Color.Parse("#1A1A1A");
    public static readonly Color Border = Color.Parse("#3A3A3A");
    public static readonly Color BadgeBg = Color.Parse("#2B2B2B");
    public static readonly Color Text = Color.Parse("#F4F4F4");
    public static readonly Color TextMuted = Color.Parse("#A0A0A0");
    public static readonly Color TextDim = Color.Parse("#606060");
    public static readonly Color TokenBlue = Color.Parse("#9CDCFE");
    public static readonly Color TokenOrange = Color.Parse("#CE9178");
}
