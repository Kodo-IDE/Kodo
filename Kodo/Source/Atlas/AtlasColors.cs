// Licensed under the GNU GPL-v3.0
using Avalonia.Media;

namespace Kodo.Atlas;

internal static class AtlasColors
{
    public static Color Folder(bool lightTheme) => lightTheme ? Color.Parse("#2F6FA8") : KodoDesignTokens.TokenBlue;

    public static Color File(bool lightTheme) => lightTheme ? Color.Parse("#1B7F6E") : KodoDesignTokens.TokenTeal;

    public static Color Symbol(bool lightTheme) => lightTheme ? Color.Parse("#9A6B1F") : KodoDesignTokens.TokenGold;
}
