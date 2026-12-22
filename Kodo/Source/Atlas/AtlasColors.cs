// Licensed under the GNU GPL-v3.0
using Avalonia.Media;

namespace Kodo.Atlas;

internal static class AtlasColors
{
    public static Color Folder(bool lightTheme) => lightTheme ? Color.Parse("#2F6FA8") : KodoDesignTokens.TokenBlue;

    public static Color File(bool lightTheme) => lightTheme ? Color.Parse("#1B7F6E") : KodoDesignTokens.TokenTeal;

    public static Color Symbol(bool lightTheme) => lightTheme ? Color.Parse("#9A6B1F") : KodoDesignTokens.TokenGold;

    public static Color ReferenceLink(bool lightTheme) => lightTheme ? Color.Parse("#6B7280") : Color.Parse("#A8B2C1");

    public static Color TypeLink(bool lightTheme) => lightTheme ? Color.Parse("#1D6FA5") : Color.Parse("#4FC1FF");

    public static Color FunctionLink(bool lightTheme) => lightTheme ? Color.Parse("#8A4BA8") : Color.Parse("#C586C0");

    public static Color DataLink(bool lightTheme) => lightTheme ? Color.Parse("#A65A2E") : Color.Parse("#E09A6C");

    public static Color ModuleLink(bool lightTheme) => lightTheme ? Color.Parse("#167C75") : Color.Parse("#4EC9B0");
}
