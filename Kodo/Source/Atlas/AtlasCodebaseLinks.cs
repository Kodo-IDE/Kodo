// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;

namespace Kodo.Atlas;

internal enum AtlasMapLinkKind
{
    Reference,
    Type,
    Function,
    Data,
    Module
}

internal sealed record AtlasMapLink(string SourceId, string TargetId, AtlasMapLinkKind Kind, int Weight = 1);

internal static class AtlasMapLinkKinds
{
    public static AtlasMapLinkKind ForSymbolKind(int symbolKind) => symbolKind switch
    {
        1 or 2 or 3 or 4 => AtlasMapLinkKind.Module,
        5 or 10 or 11 or 19 or 23 or 26 => AtlasMapLinkKind.Type,
        6 or 9 or 12 or 25 => AtlasMapLinkKind.Function,
        7 or 8 or 13 or 14 or 15 or 16 or 17 or 18 or 20 or 21 or 22 or 24 => AtlasMapLinkKind.Data,
        _ => AtlasMapLinkKind.Reference
    };

    public static string Label(AtlasMapLinkKind kind) => kind switch
    {
        AtlasMapLinkKind.Type => "type uses",
        AtlasMapLinkKind.Function => "function uses",
        AtlasMapLinkKind.Data => "data uses",
        AtlasMapLinkKind.Module => "module uses",
        _ => "symbol uses"
    };

    public static int SymbolPriority(int symbolKind) => ForSymbolKind(symbolKind) switch
    {
        AtlasMapLinkKind.Type => 0,
        AtlasMapLinkKind.Function => 1,
        AtlasMapLinkKind.Data => 2,
        AtlasMapLinkKind.Module => 3,
        _ => 4
    };
}
