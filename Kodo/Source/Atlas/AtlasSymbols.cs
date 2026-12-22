// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Kodo.Atlas;

internal readonly record struct AtlasSymbolRange(int StartLine, int StartCharacter, int EndLine, int EndCharacter)
{
    public static AtlasSymbolRange Empty => new(0, 0, 0, 0);
}

internal sealed record AtlasParsedSymbol(
    string Name,
    int Kind,
    AtlasSymbolRange Range,
    AtlasSymbolRange SelectionRange,
    IReadOnlyList<AtlasParsedSymbol> Children);

internal static class AtlasSymbolParser
{
    public static IReadOnlyList<AtlasParsedSymbol> Parse(JsonElement result)
    {
        if (result.ValueKind == JsonValueKind.Array)
        {
            var symbols = new List<AtlasParsedSymbol>();
            foreach (var element in result.EnumerateArray())
                if (ParseSymbol(element) is { } symbol)
                    symbols.Add(symbol);
            return symbols;
        }

        return ParseSymbol(result) is { } single ? [single] : [];
    }

    public static IReadOnlyList<AtlasParsedSymbol> FromAnalyzer(
        IReadOnlyList<LangRuleSymbol> symbols,
        Func<int, (int Line, int Character)> positionOf,
        int textLength)
    {
        var results = new List<AtlasParsedSymbol>(symbols.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var symbol in symbols)
        {
            if (symbol is null || !symbol.IsDeclaration || string.IsNullOrWhiteSpace(symbol.Name)) continue;

            var start = Math.Clamp(symbol.Start, 0, textLength);
            if (!seen.Add($"{start}:{symbol.Name}")) continue;

            var end = Math.Clamp(start + Math.Max(0, symbol.Length), start, textLength);
            var (startLine, startCharacter) = positionOf(start);
            var (endLine, endCharacter) = positionOf(end);
            results.Add(new AtlasParsedSymbol(
                symbol.Name,
                AtlasSymbolKinds.FromLabel(symbol.Kind),
                new AtlasSymbolRange(startLine, startCharacter, endLine, endCharacter),
                new AtlasSymbolRange(startLine, startCharacter, startLine, startCharacter),
                []));
        }

        results.Sort((left, right) => left.Range.StartLine != right.Range.StartLine
            ? left.Range.StartLine.CompareTo(right.Range.StartLine)
            : left.Range.StartCharacter.CompareTo(right.Range.StartCharacter));
        return results;
    }

    public static int CountSymbols(IReadOnlyList<AtlasParsedSymbol> symbols)
    {
        var count = 0;
        foreach (var symbol in symbols)
            count += 1 + CountSymbols(symbol.Children);
        return count;
    }

    private static AtlasParsedSymbol? ParseSymbol(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;

        var name = element.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(name)) return null;

        var kind = element.TryGetProperty("kind", out var kindElement) && kindElement.TryGetInt32(out var parsedKind)
            ? parsedKind
            : 0;

        var range = AtlasSymbolRange.Empty;
        if (element.TryGetProperty("range", out var rangeElement) && TryReadRange(rangeElement, out var parsedRange))
            range = parsedRange;
        else if (element.TryGetProperty("location", out var location) &&
                 location.ValueKind == JsonValueKind.Object &&
                 location.TryGetProperty("range", out var locationRange) &&
                 TryReadRange(locationRange, out var parsedLocationRange))
            range = parsedLocationRange;
        else if (element.TryGetProperty("selectionRange", out var fallbackRange) && TryReadRange(fallbackRange, out var parsedFallback))
            range = parsedFallback;

        var selection = range;
        if (element.TryGetProperty("selectionRange", out var selectionElement) && TryReadRange(selectionElement, out var parsedSelection))
            selection = parsedSelection;

        var children = new List<AtlasParsedSymbol>();
        if (element.TryGetProperty("children", out var childrenElement) && childrenElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in childrenElement.EnumerateArray())
                if (ParseSymbol(child) is { } parsedChild)
                    children.Add(parsedChild);
        }

        return new AtlasParsedSymbol(name, kind, range, selection, children);
    }

    private static bool TryReadRange(JsonElement element, out AtlasSymbolRange range)
    {
        range = AtlasSymbolRange.Empty;
        if (element.ValueKind != JsonValueKind.Object) return false;
        if (!element.TryGetProperty("start", out var start) || !element.TryGetProperty("end", out var end)) return false;
        if (start.ValueKind != JsonValueKind.Object || end.ValueKind != JsonValueKind.Object) return false;

        range = new AtlasSymbolRange(
            ReadPosition(start, "line"),
            ReadPosition(start, "character"),
            ReadPosition(end, "line"),
            ReadPosition(end, "character"));
        return true;
    }

    private static int ReadPosition(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetInt32(out var parsed) ? Math.Max(0, parsed) : 0;
}

internal static class AtlasSymbolKinds
{
    public static int FromLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return 0;

        var normalized = label.Trim().ToLowerInvariant();
        if (normalized.Contains("enum member", StringComparison.Ordinal)) return 22;
        if (normalized.Contains("type parameter", StringComparison.Ordinal)) return 26;

        var exact = normalized switch
        {
            "file" => 1,
            "module" => 2,
            "namespace" => 3,
            "package" => 4,
            "class" => 5,
            "method" => 6,
            "property" => 7,
            "field" => 8,
            "constructor" => 9,
            "enum" => 10,
            "interface" or "protocol" or "trait" => 11,
            "function" or "fn" or "func" or "procedure" or "routine" => 12,
            "variable" or "var" or "let" => 13,
            "constant" or "const" => 14,
            "string" => 15,
            "number" => 16,
            "boolean" => 17,
            "array" => 18,
            "object" => 19,
            "key" => 20,
            "null" => 21,
            "struct" or "record" => 23,
            "event" => 24,
            "operator" => 25,
            _ => 0
        };
        if (exact > 0) return exact;

        if (normalized.Contains("method", StringComparison.Ordinal)) return 6;
        if (normalized.Contains("func", StringComparison.Ordinal)) return 12;
        if (normalized.Contains("class", StringComparison.Ordinal)) return 5;
        if (normalized.Contains("interface", StringComparison.Ordinal)) return 11;
        if (normalized.Contains("struct", StringComparison.Ordinal) || normalized.Contains("record", StringComparison.Ordinal)) return 23;
        if (normalized.Contains("enum", StringComparison.Ordinal)) return 10;
        if (normalized.Contains("property", StringComparison.Ordinal)) return 7;
        if (normalized.Contains("field", StringComparison.Ordinal)) return 8;
        if (normalized.Contains("const", StringComparison.Ordinal)) return 14;
        if (normalized.Contains("var", StringComparison.Ordinal)) return 13;
        if (normalized.Contains("heading", StringComparison.Ordinal) || normalized.Contains("section", StringComparison.Ordinal)) return 3;
        return 0;
    }

    public static bool IsCallable(int kind) => kind is 6 or 9 or 12 or 25;

    public static string Icon(int kind) => IsCallable(kind)
        ? KodoIcons.SymbolFunction
        : kind switch
        {
            1 or 2 or 3 or 4 => KodoIcons.SymbolNamespace,
            5 or 10 or 11 or 19 or 23 or 26 => KodoIcons.SymbolType,
            7 or 20 or 22 or 24 => KodoIcons.SymbolProperty,
            8 or 13 or 14 or 15 or 16 or 17 or 18 or 21 => KodoIcons.SymbolVariable,
            _ => KodoIcons.SymbolKeyword
        };

    public static string Label(int kind) => kind switch
    {
        1 => "file",
        2 => "module",
        3 => "namespace",
        4 => "package",
        5 => "class",
        6 => "method",
        7 => "property",
        8 => "field",
        9 => "constructor",
        10 => "enum",
        11 => "interface",
        12 => "function",
        13 => "variable",
        14 => "constant",
        15 => "string",
        16 => "number",
        17 => "boolean",
        18 => "array",
        19 => "object",
        20 => "key",
        21 => "null",
        22 => "enum member",
        23 => "struct",
        24 => "event",
        25 => "operator",
        26 => "type parameter",
        _ => "symbol"
    };
}

public sealed record AtlasSidebarSymbol(string Name, string Kind, string Icon, string Detail, string NodeId);
