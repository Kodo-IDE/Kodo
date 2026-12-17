// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;

namespace Kodo.Atlas;

internal enum AtlasRelationKind
{
    References,
    Calls,
    DependsOn
}

internal static class AtlasRelationKinds
{
    public static AtlasEdgeKind ToEdgeKind(AtlasRelationKind kind) => kind switch
    {
        AtlasRelationKind.Calls => AtlasEdgeKind.Calls,
        AtlasRelationKind.DependsOn => AtlasEdgeKind.DependsOn,
        _ => AtlasEdgeKind.References
    };

    public static AtlasRelationKind FromEdgeKind(AtlasEdgeKind kind) => kind switch
    {
        AtlasEdgeKind.Calls => AtlasRelationKind.Calls,
        AtlasEdgeKind.DependsOn => AtlasRelationKind.DependsOn,
        _ => AtlasRelationKind.References
    };

    public static bool IsSemantic(AtlasEdgeKind kind) => kind is AtlasEdgeKind.References or AtlasEdgeKind.Calls or AtlasEdgeKind.DependsOn;

    public static string Label(AtlasRelationKind kind, bool outgoing) => kind switch
    {
        AtlasRelationKind.Calls => outgoing ? "Calls" : "Called by",
        AtlasRelationKind.DependsOn => outgoing ? "Depends on" : "Used by",
        _ => outgoing ? "References" : "Referenced by"
    };

    public static string Title(AtlasRelationKind kind) => kind switch
    {
        AtlasRelationKind.Calls => "calls",
        AtlasRelationKind.DependsOn => "file dependencies",
        _ => "references"
    };

    public static string Icon(AtlasRelationKind kind) => kind switch
    {
        AtlasRelationKind.Calls => KodoIcons.SymbolFunction,
        AtlasRelationKind.DependsOn => KodoIcons.DocumentSymbols,
        _ => KodoIcons.FindReferences
    };
}

internal sealed record AtlasRelationship(
    string SourceId,
    string TargetId,
    AtlasRelationKind Kind,
    AtlasProvenance Provenance,
    string? SourceFile = null,
    int SourceLine = 0,
    int SourceCharacter = 0,
    string? TargetFile = null,
    int TargetLine = 0,
    int TargetCharacter = 0,
    int Occurrences = 1,
    int Revision = 0)
{
    public string Key => RelationshipKey(SourceId, TargetId, Kind);

    public AtlasEdge ToEdge() => new(SourceId, TargetId, AtlasRelationKinds.ToEdgeKind(Kind), Provenance);

    public AtlasRelationship Merge(AtlasRelationship other)
    {
        var occurrences = Math.Max(1, Occurrences) + Math.Max(1, other.Occurrences);
        var provenance = Provenance == AtlasProvenance.LanguageServer ? Provenance : other.Provenance;
        return this with
        {
            Occurrences = occurrences,
            Provenance = provenance,
            Revision = Math.Max(Revision, other.Revision)
        };
    }

    public static string RelationshipKey(string sourceId, string targetId, AtlasRelationKind kind) =>
        string.Concat(sourceId, "\u001f", targetId, "\u001f", ((int)kind).ToString(System.Globalization.CultureInfo.InvariantCulture));
}

internal readonly record struct AtlasRelationshipFilter(bool ShowStructure, bool ShowReferences, bool ShowCalls, bool ShowDependencies)
{
    public static AtlasRelationshipFilter All => new(true, true, true, true);

    public bool IsVisible(AtlasRelationKind kind) => kind switch
    {
        AtlasRelationKind.Calls => ShowCalls,
        AtlasRelationKind.DependsOn => ShowDependencies,
        _ => ShowReferences
    };

    public bool IsVisible(AtlasEdgeKind kind) => kind switch
    {
        AtlasEdgeKind.Contains => ShowStructure,
        AtlasEdgeKind.Calls => ShowCalls,
        AtlasEdgeKind.DependsOn => ShowDependencies,
        AtlasEdgeKind.References => ShowReferences,
        _ => ShowStructure
    };

    public AtlasRelationshipFilter With(AtlasRelationKind kind, bool visible) => kind switch
    {
        AtlasRelationKind.Calls => this with { ShowCalls = visible },
        AtlasRelationKind.DependsOn => this with { ShowDependencies = visible },
        _ => this with { ShowReferences = visible }
    };

    public int HiddenCount => (ShowStructure ? 0 : 1) + (ShowReferences ? 0 : 1) + (ShowCalls ? 0 : 1) + (ShowDependencies ? 0 : 1);

    public bool IsEverythingVisible => HiddenCount == 0;
}

public sealed record AtlasRelationshipRow(string Name, string Relationship, string Detail, string Icon, string NodeId, bool IsOutgoing);

internal sealed record AtlasDeclarationCandidate(string Name, AtlasResolvedLocation Declaration);

internal readonly record struct AtlasIdentifierMatch(string Name, int Offset, AtlasResolvedLocation Declaration);

internal static class AtlasSourceScan
{
    public static IReadOnlyList<AtlasIdentifierMatch> FindIdentifiers(
        string? text,
        IReadOnlyList<AtlasDeclarationCandidate> candidates,
        int maximum) =>
        CreateIndex(candidates).FindIdentifiers(text, maximum);

    public static AtlasSourceIndex CreateIndex(IReadOnlyList<AtlasDeclarationCandidate> candidates) => new(candidates);

    internal static bool IsIdentifierStart(char value) => char.IsLetter(value) || value == '_';

    internal static bool IsIdentifierPart(char value) => char.IsLetterOrDigit(value) || value == '_';
}

internal sealed class AtlasSourceIndex
{
    private readonly Dictionary<string, List<AtlasResolvedLocation>> _byName;

    public AtlasSourceIndex(IReadOnlyList<AtlasDeclarationCandidate> candidates)
    {
        _byName = new Dictionary<string, List<AtlasResolvedLocation>>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            if (!_byName.TryGetValue(candidate.Name, out var declarations))
            {
                declarations = [];
                _byName[candidate.Name] = declarations;
            }
            if (declarations.Count < 8) declarations.Add(candidate.Declaration);
        }
    }

    public IReadOnlyList<AtlasIdentifierMatch> FindIdentifiers(string? text, int maximum, string? excludeFilePath = null)
    {
        if (string.IsNullOrEmpty(text) || _byName.Count == 0 || maximum <= 0) return [];

        var matches = new List<AtlasIdentifierMatch>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        while (index < text.Length)
        {
            if (!AtlasSourceScan.IsIdentifierStart(text[index]))
            {
                index++;
                continue;
            }

            var start = index;
            while (index < text.Length && AtlasSourceScan.IsIdentifierPart(text[index])) index++;

            var length = index - start;
            if (length < 3 || length > 128) continue;

            var name = text.Substring(start, length);
            if (!seenNames.Add(name)) continue;
            if (!_byName.TryGetValue(name, out var declarations)) continue;

            AtlasResolvedLocation? matched = null;
            foreach (var declaration in declarations)
            {
                if (excludeFilePath is not null && FileSystemPaths.Equals(declaration.FilePath, excludeFilePath)) continue;
                matched = declaration;
                break;
            }

            if (matched is null) continue;
            matches.Add(new AtlasIdentifierMatch(name, start, matched.Value));
            if (matches.Count >= maximum) break;
        }

        return matches;
    }

    private static bool IsIdentifierStart(char value) => char.IsLetter(value) || value == '_';

    private static bool IsIdentifierPart(char value) => char.IsLetterOrDigit(value) || value == '_';
}

internal static class AtlasSymbolLocator
{
    public static AtlasParsedSymbol? FindContaining(IReadOnlyList<AtlasParsedSymbol>? symbols, int line, int character)
    {
        if (symbols is null || symbols.Count == 0) return null;

        AtlasParsedSymbol? best = null;
        foreach (var symbol in symbols)
        {
            if (Contains(symbol.Range, line, character))
            {
                var inner = FindContaining(symbol.Children, line, character);
                var candidate = inner ?? symbol;
                if (best is null || IsTighter(candidate.Range, best.Range))
                    best = candidate;
                continue;
            }

            if (character < 0 && symbol.Range.StartLine <= line && symbol.Range.EndLine >= line)
            {
                var inner = FindContaining(symbol.Children, line, character);
                var candidate = inner ?? symbol;
                if (best is null || IsTighter(candidate.Range, best.Range))
                    best = candidate;
            }
        }

        return best;
    }

    private static bool Contains(AtlasSymbolRange range, int line, int character)
    {
        if (line < range.StartLine || line > range.EndLine) return false;
        if (line == range.StartLine && character >= 0 && character < range.StartCharacter) return false;
        if (line == range.EndLine && character >= 0 && character > range.EndCharacter) return false;
        return true;
    }

    private static bool IsTighter(AtlasSymbolRange candidate, AtlasSymbolRange current)
    {
        var candidateSpan = (candidate.EndLine - candidate.StartLine) * 100000 + (candidate.EndCharacter - candidate.StartCharacter);
        var currentSpan = (current.EndLine - current.StartLine) * 100000 + (current.EndCharacter - current.StartCharacter);
        return candidateSpan < currentSpan;
    }

    public static AtlasSymbolRange? FindRange(IReadOnlyList<AtlasParsedSymbol>? symbols, string name, int line)
    {
        if (symbols is null) return null;

        foreach (var symbol in symbols)
        {
            if (string.Equals(symbol.Name, name, StringComparison.Ordinal) && symbol.Range.StartLine == line)
                return symbol.Range;

            var inner = FindRange(symbol.Children, name, line);
            if (inner is not null) return inner;
        }

        return null;
    }
}
