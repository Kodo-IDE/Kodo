// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Fluent2Palette = Avalonia.Themes.Fluent2.ColorPaletteResources;
using Fluent2Theme = Avalonia.Themes.Fluent2.Fluent2Theme;

namespace Kodo;

internal static class ThemeManager
{
    public static void Apply()
    {
        if (Application.Current is not { } app)
            return;

        var styles = app.Styles;
        var themeIndex = 0;

        for (var i = 0; i < styles.Count; i++)
        {
            if (styles[i] is not Fluent2Theme)
                continue;

            themeIndex = i;
            styles.RemoveAt(i);
            break;
        }

        styles.Insert(themeIndex, CreateFluent2());
    }

    private static Fluent2Theme CreateFluent2()
    {
        var theme = new Fluent2Theme();
        theme.Palettes[ThemeVariant.Dark] = new Fluent2Palette { Accent = Color.Parse("#8C00FF") };
        theme.Palettes[ThemeVariant.Light] = new Fluent2Palette { Accent = Color.Parse("#7B00FF") };
        return theme;
    }
}
