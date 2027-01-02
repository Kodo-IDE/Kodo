// Licensed under the GNU GPL-v3.0
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AvaloniaEdit.Document;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace Kodo.Models;

internal sealed class SpanOverlapIndex
{
    public static readonly SpanOverlapIndex Empty = new([], [], [], []);

    private readonly int[] _starts;
    private readonly long[] _ends;
    private readonly int[] _order;
    private readonly long[] _subtreeMaxEnd;

    private SpanOverlapIndex(int[] starts, long[] ends, int[] order, long[] subtreeMaxEnd)
    {
        _starts = starts;
        _ends = ends;
        _order = order;
        _subtreeMaxEnd = subtreeMaxEnd;
    }

    public static SpanOverlapIndex Build<T>(IReadOnlyList<T> spans, Func<T, int> startSelector, Func<T, long> endSelector)
    {
        var count = spans.Count;
        var order = Enumerable.Range(0, count).OrderBy(i => startSelector(spans[i])).ToArray();
        var starts = new int[count];
        var ends = new long[count];
        for (var i = 0; i < count; i++)
        {
            starts[i] = startSelector(spans[order[i]]);
            ends[i] = endSelector(spans[order[i]]);
        }
        var subtreeMaxEnd = new long[count * 4];
        var index = new SpanOverlapIndex(starts, ends, order, subtreeMaxEnd);
        if (count > 0) index.Build(1, 0, count);
        return index;
    }

    public bool Overlaps(long start, int endInclusive)
    {
        var limit = UpperBound(endInclusive);
        return limit > 0 && Overlaps(1, 0, _starts.Length, limit, start);
    }

    public void Collect(long start, int endInclusive, List<int> result)
    {
        result.Clear();
        var limit = UpperBound(endInclusive);
        if (limit > 0) Collect(1, 0, _starts.Length, limit, start, result);
        if (result.Count > 1) result.Sort();
    }

    private long Build(int node, int left, int right)
    {
        if (right - left == 1) return _subtreeMaxEnd[node] = _ends[left];
        var middle = left + (right - left) / 2;
        return _subtreeMaxEnd[node] = Math.Max(Build(node * 2, left, middle), Build(node * 2 + 1, middle, right));
    }

    private int UpperBound(int endInclusive)
    {
        var low = 0;
        var high = _starts.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_starts[middle] <= endInclusive) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private bool Overlaps(int node, int left, int right, int limit, long start)
    {
        if (left >= limit || _subtreeMaxEnd[node] <= start) return false;
        if (right - left == 1) return true;
        var middle = left + (right - left) / 2;
        return Overlaps(node * 2, left, middle, limit, start) || Overlaps(node * 2 + 1, middle, right, limit, start);
    }

    private void Collect(int node, int left, int right, int limit, long start, List<int> result)
    {
        if (left >= limit || _subtreeMaxEnd[node] <= start) return;
        if (right - left == 1)
        {
            result.Add(_order[left]);
            return;
        }
        var middle = left + (right - left) / 2;
        Collect(node * 2, left, middle, limit, start, result);
        Collect(node * 2 + 1, middle, right, limit, start, result);
    }
}

public enum LineEnding
{
    LF,
    CRLF,
    CR
}

internal enum UnsavedTabAction
{
    Save,
    Discard,
    Cancel
}

public class EditorTab : INotifyPropertyChanged
{
    private readonly Dictionary<Guid, EditorViewState> _viewStates = new();
    private string _content = string.Empty;
    private bool _isDirty;
    private bool _isSelected;
    private bool _isPinned;
    private bool _isPrimaryPaneSelected;
    private bool _isSecondaryPaneSelected;
    private bool _isRenamingInPrimaryPane;
    private bool _isRenamingInSecondaryPane;
    private IBrush _backgroundBrush = Brushes.Transparent;
    private IBrush _foregroundBrush = Brushes.White;

    public EditorTab(string path, string displayName, string content, bool isUntitled = false, LineEnding lineEnding = LineEnding.CRLF)
    {
        Path = path;
        DisplayName = displayName;
        _content = content;
        IsUntitled = isUntitled;
        LineEnding = lineEnding;
    }

    public string Path { get; set; }

    public string DisplayName { get; private set; }

    public string Icon => FileTreeItem.GetFileIcon(DisplayName);

    public bool IsUntitled { get; set; }

    public LineEnding LineEnding { get; set; }

    internal TextDocument? Document { get; set; }

    internal bool PendingRestoreLoad { get; set; }

    internal Task? PendingRestoreLoadTask { get; set; }

    internal string? PendingRestoreText { get; set; }

    internal ITextSourceVersion? IndentationDetectionVersion { get; set; }

    internal (bool InsertSpaces, int TabSize)? DetectedIndentation { get; set; }

    public static readonly System.Text.Encoding DefaultEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public System.Text.Encoding Encoding { get; set; } = DefaultEncoding;

    public bool IsModifiedExternally { get; set; }

    public DateTime LastKnownWriteTimeUtc { get; set; }

    public long LastKnownLength { get; set; }

    public string Content
    {
        get => _content;
        set
        {
            if (_content == value)
            {
                return;
            }

            _content = value;
            OnPropertyChanged();
        }
    }

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (_isDirty == value)
            {
                return;
            }

            _isDirty = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TabTitle));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value)
            {
                return;
            }

            _isPinned = value;
            OnPropertyChanged();
        }
    }

    public bool IsPrimaryPaneSelected
    {
        get => _isPrimaryPaneSelected;
        set
        {
            if (_isPrimaryPaneSelected == value) return;
            _isPrimaryPaneSelected = value;
            OnPropertyChanged();
        }
    }

    public bool IsSecondaryPaneSelected
    {
        get => _isSecondaryPaneSelected;
        set
        {
            if (_isSecondaryPaneSelected == value) return;
            _isSecondaryPaneSelected = value;
            OnPropertyChanged();
        }
    }

    public IBrush BackgroundBrush
    {
        get => _backgroundBrush;
        set
        {
            if (Equals(_backgroundBrush, value))
            {
                return;
            }

            _backgroundBrush = value;
            OnPropertyChanged();
        }
    }

    public IBrush ForegroundBrush
    {
        get => _foregroundBrush;
        set
        {
            if (Equals(_foregroundBrush, value))
            {
                return;
            }

            _foregroundBrush = value;
            OnPropertyChanged();
        }
    }

    public string TabTitle => IsDirty ? $"{DisplayName} •" : DisplayName;

    private bool _isRenaming;
    private string _renameText = string.Empty;

    public bool IsRenaming
    {
        get => _isRenaming;
        set
        {
            if (_isRenaming == value) return;
            _isRenaming = value;
            OnPropertyChanged();
            if (!value)
            {
                IsRenamingInPrimaryPane = false;
                IsRenamingInSecondaryPane = false;
            }
        }
    }

    public bool IsRenamingInPrimaryPane
    {
        get => _isRenamingInPrimaryPane;
        set { if (_isRenamingInPrimaryPane == value) return; _isRenamingInPrimaryPane = value; OnPropertyChanged(); }
    }

    public bool IsRenamingInSecondaryPane
    {
        get => _isRenamingInSecondaryPane;
        set { if (_isRenamingInSecondaryPane == value) return; _isRenamingInSecondaryPane = value; OnPropertyChanged(); }
    }

    public string RenameText
    {
        get => _renameText;
        set { if (_renameText == value) return; _renameText = value; OnPropertyChanged(); }
    }

    internal EditorViewState GetViewState(Guid paneId)
    {
        if (!_viewStates.TryGetValue(paneId, out var state))
        {
            state = new EditorViewState();
            _viewStates.Add(paneId, state);
        }

        return state;
    }

    private int _errorCount;
    private int _warningCount;
    private int _infoCount;
    private int _unusedCount;
    private string _diagnosticsText = string.Empty;
    private string _diagnosticsTooltip = string.Empty;

    public int ErrorCount => _errorCount;
    public int WarningCount => _warningCount;
    public int InfoCount => _infoCount;
    public int UnusedCount => _unusedCount;

    public bool HasDiagnostics => _errorCount > 0 || _warningCount > 0 || _infoCount > 0 || _unusedCount > 0;
    public bool HasErrorDiagnostics => _errorCount > 0;

    public string DiagnosticsText => _diagnosticsText;
    public string DiagnosticsTooltip => _diagnosticsTooltip;

    public int DiagnosticsSeverity
    {
        get
        {
            if (_errorCount > 0) return 3;
            if (_warningCount > 0) return 2;
            if (_infoCount > 0 || _unusedCount > 0) return 1;
            return 0;
        }
    }

    public void UpdateDiagnostics(int errors, int warnings, int infos, int unused)
    {
        if (_errorCount == errors && _warningCount == warnings && _infoCount == infos && _unusedCount == unused)
            return;
        _errorCount = errors;
        _warningCount = warnings;
        _infoCount = infos;
        _unusedCount = unused;

        if (errors == 0 && warnings == 0 && infos == 0 && unused == 0)
        {
            _diagnosticsText = string.Empty;
            _diagnosticsTooltip = "No problems";
        }
        else
        {
            var parts = new List<string>();
            if (errors > 0) parts.Add($"{errors} error{(errors == 1 ? "" : "s")}");
            if (warnings > 0) parts.Add($"{warnings} warning{(warnings == 1 ? "" : "s")}");
            if (infos > 0) parts.Add($"{infos} info");
            if (unused > 0) parts.Add($"{unused} unused");
            _diagnosticsText = string.Join(" • ", parts);
            _diagnosticsTooltip = string.Join(Environment.NewLine, parts.Select(p => $"• {p}"));
        }

        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(InfoCount));
        OnPropertyChanged(nameof(UnusedCount));
        OnPropertyChanged(nameof(HasDiagnostics));
        OnPropertyChanged(nameof(HasErrorDiagnostics));
        OnPropertyChanged(nameof(DiagnosticsText));
        OnPropertyChanged(nameof(DiagnosticsTooltip));
        OnPropertyChanged(nameof(DiagnosticsSeverity));
    }

    public void ClearDiagnostics() => UpdateDiagnostics(0, 0, 0, 0);

    private string _gitStatusText = string.Empty;
    private string _gitStatusTooltip = string.Empty;
    private IBrush _gitStatusBrush = Brushes.Transparent;

    public string GitStatusText => _gitStatusText;
    public string GitStatusTooltip => _gitStatusTooltip;
    public IBrush GitStatusBrush => _gitStatusBrush;
    public bool HasGitStatus => _gitStatusText.Length > 0;

    internal void UpdateGitStatus(string? text, string? tooltip, IBrush? brush)
    {
        text ??= string.Empty;
        tooltip ??= string.Empty;
        brush ??= Brushes.Transparent;
        if (_gitStatusText == text && _gitStatusTooltip == tooltip && ReferenceEquals(_gitStatusBrush, brush))
            return;
        _gitStatusText = text;
        _gitStatusTooltip = tooltip;
        _gitStatusBrush = brush;
        OnPropertyChanged(nameof(GitStatusText));
        OnPropertyChanged(nameof(GitStatusTooltip));
        OnPropertyChanged(nameof(GitStatusBrush));
        OnPropertyChanged(nameof(HasGitStatus));
    }

    public void Rename(string path, string displayName)
    {
        Path = path;
        DisplayName = displayName;
        IsUntitled = false;
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(Icon));
    }

    internal void SetDisplayName(string displayName)
    {
        if (string.Equals(DisplayName, displayName, StringComparison.Ordinal))
            return;
        DisplayName = displayName;
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(Icon));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

internal sealed class EditorPaneState
{
    public Guid Id { get; } = Guid.NewGuid();

    public ObservableCollection<EditorTab> Tabs { get; } = new();

    public bool AddTab(EditorTab tab)
    {
        if (Tabs.Contains(tab))
            return false;
        Tabs.Add(tab);
        return true;
    }

    internal static bool MoveTabMembership(EditorPaneState source, EditorPaneState destination, EditorTab tab)
    {
        var removedFromSource = source.Tabs.Remove(tab);
        var addedToDestination = destination.AddTab(tab);
        return removedFromSource || addedToDestination;
    }

    public EditorTab? ActiveTab { get; set; }

    public long InsightCacheSignature { get; set; } = -1;

    public Bitmap? ImagePreview { get; set; }

    public EditorTab? ImagePreviewTab { get; set; }

    public string? ImagePreviewPath { get; set; }

    public EditorTab? PendingImageScrollRestoreTab { get; set; }
}

internal sealed class EditorViewState
{
    public bool HasTextViewState { get; set; }

    public int TopLineNumber { get; set; } = 1;

    public double ScrollOffsetY { get; set; }

    public double ScrollOffsetX { get; set; }

    public int CaretOffset { get; set; }

    public bool HasImageViewState { get; set; }

    public double ImageZoomLevel { get; set; } = 1.0;

    public double ImageScrollOffsetX { get; set; }

    public double ImageScrollOffsetY { get; set; }
}

public class FileTreeItem : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isRenaming;
    private string _renameText = string.Empty;
    private string _name = string.Empty;
    private string? _iconText;
    private int _errorCount;

    public string FullPath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public int Depth { get; init; }
    internal int ExpansionRequestVersion { get; set; }

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Icon));
        }
    }

    public string? IconText
    {
        get => _iconText;
        set
        {
            if (_iconText == value) return;
            _iconText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Icon));
        }
    }

    public bool IsRenaming
    {
        get => _isRenaming;
        set { if (_isRenaming == value) return; _isRenaming = value; OnPropertyChanged(); }
    }

    public string RenameText
    {
        get => _renameText;
        set { if (_renameText == value) return; _renameText = value; OnPropertyChanged(); }
    }

    public void ApplyRenamedName(string name)
    {
        Name = name;
        RenameText = name;
        IconText = null;
        OnPropertyChanged(nameof(Icon));
    }

    public double IndentWidth => Depth * 14.0;

    public IEnumerable<int> GuideLevels => Enumerable.Range(0, Depth);

    public string ChevronText => IsDirectory ? (_isExpanded ? "↓" : "→") : string.Empty;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChevronText));
            OnPropertyChanged(nameof(Icon));
        }
    }

    public string Icon => !string.IsNullOrWhiteSpace(IconText)
        ? IconText
        : IsDirectory ? (_isExpanded ? "\U0001F4C2" : "\U0001F4C1") : GetFileIcon(Name);

    public int ErrorCount => _errorCount;
    public bool HasErrorDiagnostics => _errorCount > 0;
    public string ErrorCountTooltip => _errorCount == 1 ? "1 error" : $"{_errorCount} errors";

    public void UpdateErrorCount(int errors)
    {
        errors = Math.Max(0, errors);
        if (_errorCount == errors) return;
        _errorCount = errors;
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(HasErrorDiagnostics));
        OnPropertyChanged(nameof(ErrorCountTooltip));
    }

    private string _gitStatusText = string.Empty;
    private string _gitStatusTooltip = string.Empty;
    private IBrush _gitStatusBrush = Brushes.Transparent;
    private bool _hasGitDirectoryChanges;

    public string GitStatusText => _gitStatusText;
    public string GitStatusTooltip => _gitStatusTooltip;
    public IBrush GitStatusBrush => _gitStatusBrush;
    public bool HasGitStatus => _gitStatusText.Length > 0;
    public bool HasGitDirectoryChanges => _hasGitDirectoryChanges;

    internal void UpdateGitStatus(string? text, string? tooltip, IBrush? brush, bool directoryChanges = false)
    {
        text ??= string.Empty;
        tooltip ??= string.Empty;
        brush ??= Brushes.Transparent;
        if (_gitStatusText == text && _gitStatusTooltip == tooltip &&
            ReferenceEquals(_gitStatusBrush, brush) && _hasGitDirectoryChanges == directoryChanges)
            return;
        _gitStatusText = text;
        _gitStatusTooltip = tooltip;
        _gitStatusBrush = brush;
        _hasGitDirectoryChanges = directoryChanges;
        OnPropertyChanged(nameof(GitStatusText));
        OnPropertyChanged(nameof(GitStatusTooltip));
        OnPropertyChanged(nameof(GitStatusBrush));
        OnPropertyChanged(nameof(HasGitStatus));
        OnPropertyChanged(nameof(HasGitDirectoryChanges));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private const int MaxIconCacheEntries = 512;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> IconCache = new(StringComparer.OrdinalIgnoreCase);

    internal static string GetFileIcon(string fileName)
    {
        if (GetNamedFileIcon(fileName) is { Length: > 0 } named) return named;
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return IconCache.GetOrAdd(ext, _ => ResolveFileIcon(ext));
    }

    internal static string GetNamedFileIcon(string fileName) => ResolveFileNameIcon(fileName);

    private static string ResolveFileNameIcon(string fileName) => fileName.ToLowerInvariant() switch
    {
        "makefile" or "gnumakefile" => "MK",
        "dockerfile" or "docker-compose.yml" or "docker-compose.yaml" => "DOCK",
        "license" or "licence" or "copying" or "license.md" or "licence.md" or "copying.md" or "license.txt" or "licence.txt" or "copying.txt" or "notice" or "notice.md" or "notice.txt" or "copyright" or "copyright.txt" => "LIC",
        var name when name.StartsWith("license-", StringComparison.Ordinal) || name.StartsWith("licence-", StringComparison.Ordinal) => "LIC",
        "readme" => "MD",
        var name when HasDocumentSuffix(name, "readme") => "MD",
        "changelog" or "changes" or "history" => "LOG",
        var name when HasDocumentSuffix(name, "changelog") || HasDocumentSuffix(name, "changes") || HasDocumentSuffix(name, "history") => "LOG",
        "contributing" => "CONTR",
        var name when HasDocumentSuffix(name, "contributing") => "CONTR",
        "security" => "SEC",
        var name when HasDocumentSuffix(name, "security") => "SEC",
        "code_of_conduct" => "COC",
        var name when HasDocumentSuffix(name, "code_of_conduct") => "COC",
        "authors" or "contributors" => "AUTH",
        var name when HasDocumentSuffix(name, "authors") || HasDocumentSuffix(name, "contributors") => "AUTH",
        "support" or "faq" or "install" or "installation" or "developing" or "maintainers" or "roadmap" => "DOC",
        var name when HasDocumentSuffix(name, "support") || HasDocumentSuffix(name, "faq") || HasDocumentSuffix(name, "install") || HasDocumentSuffix(name, "installation") || HasDocumentSuffix(name, "developing") || HasDocumentSuffix(name, "maintainers") || HasDocumentSuffix(name, "roadmap") => "DOC",
        "codeowners" or "codeowners.md" => "OWN",
        "funding.yml" => "FUND",
        "cmakelists.txt" => "CMAKE",
        "gemfile" or "rakefile" => "RB",
        ".gitignore" or ".gitattributes" or ".gitmodules" or ".gitkeep" or ".gitconfig" or ".git-blame-ignore-revs" or ".mailmap" => "GIT",
        ".editorconfig" => "CFG",
        ".npmrc" or ".nvmrc" or ".yarnrc" or ".yarnrc.yml" or ".pnpmfile.cjs" => "NODE",
        ".dockerignore" => "DOCK",
        ".env" or ".env.example" or ".env.template" => "ENV",
        "package-lock.json" or "npm-shrinkwrap.json" => "NPM",
        "yarn.lock" => "YARN",
        "pnpm-lock.yaml" => "PNPM",
        "cargo.lock" => "CARGO",
        "poetry.lock" or "pdm.lock" or "uv.lock" => "PY",
        "go.sum" => "GO",
        "docker-compose" => "DOCK",
        _ => string.Empty,
    };

    private static bool HasDocumentSuffix(string fileName, string stem) =>
        fileName.StartsWith($"{stem}.", StringComparison.Ordinal) ||
        fileName.StartsWith($"{stem}-", StringComparison.Ordinal) ||
        fileName.StartsWith($"{stem}_", StringComparison.Ordinal);

    private static string ResolveFileIcon(string ext)
    {
        if (IconCache.Count >= MaxIconCacheEntries) IconCache.Clear();
        return ext switch
        {
            ".cs" or ".csproj" or ".csx" => "C#",
            ".sln" or ".slnf" => "SLN",
            ".vb" => "VB",
            ".fs" or ".fsi" or ".fsx" => "F#",
            ".xml" => "XML",
            ".axaml" or ".xaml" => "XAML",
            ".html" or ".htm" => "HTML",
            ".json" or ".yaml" or ".yml" or ".toml" or ".jsonc" or ".jsonl" => "JSON",
            ".ini" or ".cfg" or ".conf" or ".properties" or ".editorconfig" => "CFG",
            ".env" or ".envrc" => "ENV",
            ".txt" or ".rst" or ".log" => "TXT",
            ".adoc" or ".asciidoc" => "ASC",
            ".md" or ".markdown" => "MD",
            ".tex" => "TEX",
            ".pdf" => "PDF",
            ".doc" or ".docx" or ".odt" or ".rtf" => "DOC",
            ".xls" or ".xlsx" or ".ods" => "XLS",
            ".ppt" or ".pptx" or ".odp" => "PPT",
            ".png" => "PNG",
            ".jpg" or ".jpeg" or ".jfif" => "JPG",
            ".gif" => "GIF",
            ".svg" => "SVG",
            ".ico" => "ICO",
            ".webp" => "WBP",
            ".bmp" => "BMP",
            ".tif" or ".tiff" => "TIF",
            ".heic" or ".heif" => "HEIC",
            ".avif" => "AVIF",
            ".psd" => "PSD",
            ".ai" => "AI",
            ".ttf" or ".otf" or ".woff" or ".woff2" => "FONT",
            ".py" or ".pyw" or ".pyi" => "PY",
            ".js" or ".jsx" or ".mjs" or ".cjs" => "JS",
            ".ts" or ".tsx" or ".mts" or ".cts" => "TS",
            ".vue" or ".svelte" => "UI",
            ".astro" => "ASTRO",
            ".ejs" or ".hbs" or ".handlebars" or ".pug" or ".jade" => "TPL",
            ".css" or ".scss" or ".less" => "CSS",
            ".php" => "PHP",
            ".java" => "JAVA",
            ".gradle" => "GRD",
            ".kt" or ".kts" => "KT",
            ".swift" => "SW",
            ".dart" => "DART",
            ".scala" => "SCLA",
            ".lua" => "LUA",
            ".go" => "GO",
            ".rs" => "RS",
            ".c" => "C",
            ".h" or ".hpp" or ".hxx" => "C++",
            ".cpp" or ".cc" or ".cxx" => "C++",
            ".m" or ".mm" => "OBJC",
            ".rb" or ".gemspec" or ".rake" => "RB",
            ".pl" or ".pm" => "PL",
            ".coffee" => "COFFEE",
            ".sh" or ".zsh" or ".bash" or ".fish" => "SH",
            ".bat" or ".cmd" => "BAT",
            ".ps1" or ".psm1" or ".psd1" => "PS1",
            ".sql" or ".sqlite" or ".db" => "DB",
            ".r" or ".rmd" => "R",
            ".jl" => "JL",
            ".hs" => "HS",
            ".ex" or ".exs" => "EX",
            ".erl" => "ERL",
            ".clj" or ".cljs" or ".cljc" => "CLJ",
            ".ml" or ".mli" => "ML",
            ".zig" => "ZIG",
            ".nim" => "NM",
            ".pas" => "PAS",
            ".lock" => "Lk",
            ".csv" or ".tsv" => "CSV",
            ".graphql" or ".gql" => "GQL",
            ".proto" => "PROTO",
            ".nova" => "NOVA",
            ".kox" => "KOX",
            ".exe" or ".msi" => "EXE",
            ".deb" or ".rpm" => "PKG",
            ".dll" => "DLL",
            ".gitignore" or ".gitattributes" or ".gitmodules" or ".dockerignore" => "IGNR",
            ".shine" => "SHINE",
            ".asm" or ".s" => "ASM",
            ".iss" => "ISS",
            ".zip" or ".tar" or ".gz" or ".rar" or ".7z" or ".bz2" or ".xz" or ".zst" or ".tgz" or ".jar" or ".whl" or ".nupkg" or ".apk" => "ZIP",
            ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" or ".aac" => "AUDIO",
            ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => "VIDEO",
            _ => "..",
        };
    }
}
