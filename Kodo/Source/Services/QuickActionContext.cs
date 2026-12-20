// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;

namespace Kodo.QuickActions;

public sealed record QuickActionContextInfo(
    string Category,
    string Extension,
    string Focus,
    bool? FolderOpen,
    bool? TerminalSupported);

public static class QuickActionContext
{
    private const string KeyPrefix = "qa";
    public const string AnyExtension = "-";

    private static readonly HashSet<string> EditorCategories = new(StringComparer.Ordinal)
    {
        "editor",
        "selection",
        "symbol",
        "diagnostic",
        "format",
    };

    public static string Key(string? category, string? extension, string? focus, bool folderOpen, bool terminalSupported) =>
        string.Join('|',
            KeyPrefix,
            NormalizeCategory(category),
            NormalizeExtension(extension),
            NormalizeFocus(focus),
            folderOpen ? "1" : "0",
            terminalSupported ? "1" : "0");

    public static bool TryParse(string? key, out QuickActionContextInfo info)
    {
        info = null!;
        if (string.IsNullOrWhiteSpace(key)) return false;
        var trimmed = key.Trim();
        var parts = trimmed.Split('|');
        if (parts.Length == 6 && string.Equals(parts[0], KeyPrefix, StringComparison.Ordinal))
        {
            info = new QuickActionContextInfo(
                NormalizeCategory(parts[1]),
                NormalizeExtension(parts[2]),
                NormalizeFocus(parts[3]),
                ParseFlag(parts[4]),
                ParseFlag(parts[5]));
            return true;
        }
        if (parts.Length == 3 && string.Equals(parts[0], "command", StringComparison.Ordinal))
        {
            info = new QuickActionContextInfo(NormalizeCategory(parts[1]), NormalizeExtension(parts[2]), string.Empty, null, null);
            return true;
        }
        if (parts.Length == 2)
        {
            info = new QuickActionContextInfo(NormalizeCategory(parts[0]), NormalizeExtension(parts[1]), string.Empty, null, null);
            return true;
        }
        if (parts.Length == 1)
        {
            info = new QuickActionContextInfo(NormalizeCategory(parts[0]), AnyExtension, string.Empty, null, null);
            return true;
        }
        return false;
    }

    public static int Tier(string? candidateKey, string? extension, string? focus, bool folderOpen, bool terminalSupported)
    {
        if (!TryParse(candidateKey, out var info)) return -1;
        if (info.FolderOpen == true && !folderOpen) return -1;
        if (info.TerminalSupported == true && !terminalSupported) return -1;
        if (info.FolderOpen == false && folderOpen && string.Equals(info.Category, "project", StringComparison.Ordinal)) return -1;

        var currentExtension = NormalizeExtension(extension);
        var currentFocus = NormalizeFocus(focus);
        var extensionWildcard = string.Equals(info.Extension, AnyExtension, StringComparison.Ordinal);
        var categoryMatch = CategoryMatchesFocus(info.Category, currentFocus, folderOpen) ||
                            string.Equals(info.Focus, currentFocus, StringComparison.Ordinal);
        var extensionMatch = string.Equals(info.Extension, currentExtension, StringComparison.Ordinal) ||
                             (extensionWildcard && categoryMatch);
        if (!extensionMatch && !categoryMatch) return -1;
        if (extensionMatch && categoryMatch)
        {
            if (!string.IsNullOrEmpty(info.Focus) &&
                string.Equals(info.Focus, currentFocus, StringComparison.Ordinal) &&
                string.Equals(info.Category, currentFocus, StringComparison.Ordinal) &&
                !string.Equals(currentFocus, "app", StringComparison.Ordinal))
                return 2;
            return 1;
        }
        return extensionMatch ? 1 : 0;
    }

    public static bool CategoryMatchesFocus(string? category, string? focus, bool folderOpen)
    {
        var slug = NormalizeCategory(category);
        var current = NormalizeFocus(focus);
        if (slug.Length == 0) return false;
        if (string.Equals(slug, current, StringComparison.Ordinal)) return true;
        return current switch
        {
            "editor" => EditorCategories.Contains(slug) ||
                        (folderOpen && slug is "project" or "terminal" or "git" or "search" or "file" or "run" or "build"),
            "terminal" => slug is "terminal" or "run" or "build",
            "search" => slug is "search" or "navigation" or "file",
            "git" => slug is "git" or "file",
            "atlas" => slug is "atlas" or "navigation",
            "home" => slug is "file" or "recent" or "help" or "view",
            _ => slug is "editor" or "file" or "view",
        };
    }

    public static string NormalizeCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return "command";
        var primary = category.Split('·')[0].Trim().ToLowerInvariant();
        return primary.Length == 0 ? "command" : primary;
    }

    public static string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) return AnyExtension;
        var trimmed = extension.Trim().ToLowerInvariant();
        if (trimmed is "*" or "unknown" or "-") return AnyExtension;
        return trimmed.StartsWith('.') ? trimmed : "." + trimmed;
    }

    public static string NormalizeFocus(string? focus)
    {
        if (string.IsNullOrWhiteSpace(focus)) return "app";
        return focus.Trim().ToLowerInvariant();
    }

    private static bool? ParseFlag(string value) => value switch
    {
        "1" => true,
        "0" => false,
        _ => null,
    };
}
