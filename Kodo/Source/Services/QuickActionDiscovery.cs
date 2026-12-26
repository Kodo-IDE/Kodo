// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Kodo.QuickActions;

public sealed record QuickActionCommandRegistration(
    string Id,
    string Title,
    string Category,
    string Icon,
    Func<bool>? IsAvailable,
    Func<Task> Execute);

public sealed record QuickActionDiscoveryContext(
    string FileType,
    bool HasDocument,
    bool IsFolderOpen,
    bool IsTerminalSupported,
    string Focus = "app",
    bool HasSelection = false,
    bool HasDiagnostics = false,
    int DirtyTabCount = 0,
    bool SplitVisible = false,
    bool TerminalVisible = false,
    bool ExplorerVisible = true,
    bool HasBookmarks = false,
    bool SearchVisible = false,
    bool SourceControlVisible = false);

public sealed record DiscoveredQuickAction(QuickActionItem Item, QuickActionCommandRegistration Command);

public static class QuickActionDiscovery
{
    public const double MaximumCommandRelevance = 64;

    private const int MaximumIdentifierLength = 120;
    private const int MaximumCategorySlugLength = 40;

    private static readonly string[] MaintenanceIdPrefixes =
    [
        "cmd.encoding-",
        "cmd.line-ending-",
        "cmd.indentation-",
        "cmd.change-",
    ];

    public static IReadOnlyList<DiscoveredQuickAction> Discover(
        IEnumerable<QuickActionCommandRegistration> commands,
        QuickActionDiscoveryContext context,
        IReadOnlySet<string>? coveredIds = null,
        Action<Exception>? onAvailabilityError = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var discovered = new List<DiscoveredQuickAction>();
        foreach (var command in commands)
        {
            if (!IsDiscoverable(command, coveredIds)) continue;
            if (!IsAvailable(command, onAvailabilityError)) continue;
            if (!seen.Add(command.Id.Trim())) continue;
            discovered.Add(new DiscoveredQuickAction(CreateItem(command, context), command));
        }

        return discovered;
    }

    public static bool IsDiscoverable(QuickActionCommandRegistration command, IReadOnlySet<string>? coveredIds = null)
    {
        if (string.IsNullOrWhiteSpace(command.Id) || string.IsNullOrWhiteSpace(command.Title)) return false;

        var id = command.Id.Trim();
        if (id.Length > MaximumIdentifierLength || id.Any(char.IsControl)) return false;
        if (id.StartsWith("cmd.git-", StringComparison.OrdinalIgnoreCase)) return false;
        if (QuickActionIdentity.IsSettingsChangeCommand(id)) return false;
        if (QuickActionIdentity.IsProminentButtonCommand(id)) return false;
        if (coveredIds is not null && coveredIds.Contains(id)) return false;
        return !MaintenanceIdPrefixes.Any(prefix => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsAvailable(QuickActionCommandRegistration command, Action<Exception>? onError)
    {
        if (command.IsAvailable is null) return true;
        try
        {
            return command.IsAvailable();
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            return false;
        }
    }

    public static string CategorySlug(string? category)
    {
        var primary = (category ?? string.Empty).Split('·')[0].Trim().ToLowerInvariant();
        var builder = new StringBuilder(primary.Length);
        foreach (var character in primary)
        {
            if (char.IsLetterOrDigit(character)) builder.Append(character);
            else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0) slug = "command";
        return slug.Length <= MaximumCategorySlugLength ? slug : slug[..MaximumCategorySlugLength].TrimEnd('-');
    }

    private static QuickActionItem CreateItem(QuickActionCommandRegistration command, QuickActionDiscoveryContext context)
    {
        var slug = CategorySlug(command.Category);
        var fileType = QuickActionContext.NormalizeExtension(context.FileType);
        var focus = QuickActionContext.NormalizeFocus(context.Focus);
        return new QuickActionItem
        {
            Id = command.Id.Trim(),
            Title = command.Title.Trim(),
            Icon = command.Icon,
            ContextKey = QuickActionContext.Key(slug, fileType, focus, context.IsFolderOpen, context.IsTerminalSupported),
            BaseRelevance = RelevanceFor(slug, focus, context),
            LearningFeatures =
            [
                $"command-category:{slug}",
                $"file:{fileType}",
                $"category-file:{slug}|{fileType}",
                $"focus:{focus}",
                $"category-focus:{slug}|{focus}",
                $"selection:{context.HasSelection}",
                $"diagnostic:{context.HasDiagnostics}",
                $"dirty:{context.DirtyTabCount > 0}",
                $"split:{context.SplitVisible}",
                $"terminal-visible:{context.TerminalVisible}",
                $"explorer:{context.ExplorerVisible}",
                $"bookmarks:{context.HasBookmarks}",
                $"search:{context.SearchVisible}",
                $"source-control:{context.SourceControlVisible}",
                $"project:{context.IsFolderOpen}",
                $"terminal:{context.IsTerminalSupported}",
                $"document:{context.HasDocument}",
            ],
        };
    }

    private static double RelevanceFor(string slug, string focus, QuickActionDiscoveryContext context)
    {
        var score = slug switch
        {
            "terminal" => 56,
            "run" or "build" => 55,
            "editor" => 54,
            "search" => 52,
            "navigation" or "git" => 49,
            "file" => 47,
            "view" => 45,
            "appearance" or "preferences" => 44,
            "help" => 42,
            _ => 45,
        };
        if (slug == focus) score += 6;
        else if (slug == "terminal" && (context.TerminalVisible || context.IsTerminalSupported && context.IsFolderOpen)) score += 4;
        else if (slug == "search" && context.SearchVisible) score += 4;
        else if (slug == "git" && context.SourceControlVisible) score += 4;
        else if (slug == "editor" && context.HasSelection) score += 3;
        return Math.Min(MaximumCommandRelevance, score);
    }
}
