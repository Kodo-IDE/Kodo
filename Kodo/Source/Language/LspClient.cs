// Licensed under the GNU GPL-v3.0
#pragma warning disable CA1416
using Kodo.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

internal sealed class LspClient : IDisposable
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(15);
    private static readonly bool TraceEnabled = Environment.GetEnvironmentVariable("KODO_LSP_TRACE") == "1";

    private readonly LspConfiguration _config;
    private readonly string _workspaceRoot;
    private Process? _process;
    private StreamWriter? _writer;
    private readonly ConcurrentDictionary<JsonRpcId, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly Dictionary<string, string> _registeredCapabilities = new(StringComparer.Ordinal);
    private readonly object _capabilityGate = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _readLoop;
    private Task? _stderrLoop;
    private int _nextId = 1;
    private readonly object _writeGate = new();
    private readonly HashSet<PendingWrite> _writes = new();
    private Task _writeTail = Task.CompletedTask;
    private Exception? _transportError;

    private sealed class PendingWrite
    {
        public required Func<string> Serialize { get; init; }
        public CancellationToken CancellationToken { get; init; }
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Writing { get; set; }
    }

    private readonly StringBuilder _stderrBuffer = new();
    private int _stderrLoggedChars;
    private int _stderrTruncationLogged;
    private bool _disposed;
    private bool _shutdownRequested;
    private string _shutdownReason = "";

    public bool IsStarted
    {
        get
        {
            lock (_writeGate)
            {
                if (_transportError is not null || _process is null) return false;
                try { return !_process.HasExited; }
                catch { return false; }
            }
        }
    }
    public bool IsInitialized { get; private set; }
    internal LspConfiguration Configuration => _config;

    private string? ResolvedExecutablePath => string.IsNullOrWhiteSpace(_config.Command) ? null : _config.Command;
    internal string ClientWorkspaceRoot => _workspaceRoot;
    public string Id => _config.Command;
    public IReadOnlyList<string> SemanticTokenTypes { get; private set; } = Array.Empty<string>();

    private string _positionEncoding = "utf-16";

    private readonly record struct JsonRpcId(string? StringValue, long NumericValue, bool IsString)
    {
        public static bool TryCreate(JsonElement value, out JsonRpcId id)
        {
            if (value.ValueKind == JsonValueKind.String)
            {
                id = new JsonRpcId(value.GetString() ?? string.Empty, 0, true);
                return true;
            }
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var numeric))
            {
                id = new JsonRpcId(null, numeric, false);
                return true;
            }
            id = default;
            return false;
        }
    }
    public string PositionEncoding => _positionEncoding;

    public bool SupportsIncrementalSync()
    {
        if (ServerCapabilities is not JsonElement caps || caps.ValueKind != JsonValueKind.Object) return false;
        if (!caps.TryGetProperty("textDocumentSync", out var sync)) return false;
        if (sync.ValueKind == JsonValueKind.Number) return sync.TryGetInt32(out var syncKind) && syncKind == 2;
        if (sync.ValueKind == JsonValueKind.Object && sync.TryGetProperty("change", out var change) && change.ValueKind == JsonValueKind.Number)
            return change.TryGetInt32(out var changeKind) && changeKind == 2;
        return false;
    }

    public bool Supports(string method)
    {
        lock (_capabilityGate)
            if (_registeredCapabilities.Values.Contains(method, StringComparer.Ordinal) ||
                method == "textDocument/semanticTokens/full" && _registeredCapabilities.Values.Contains("textDocument/semanticTokens", StringComparer.Ordinal))
                return true;
        if (ServerCapabilities is not JsonElement caps || caps.ValueKind != JsonValueKind.Object) return false;
        if (method == "codeAction/resolve")
            return SupportsCodeActionResolve(caps);
        if (method is "textDocument/prepareCallHierarchy" or "callHierarchy/incomingCalls" or "callHierarchy/outgoingCalls")
            return caps.TryGetProperty("callHierarchyProvider", out var callHierarchy) &&
                   callHierarchy.ValueKind is JsonValueKind.True or JsonValueKind.Object;
        if (method == "textDocument/didSave")
            return SupportsDidSaveNotification(caps);
        var property = method switch
        {
            "textDocument/signatureHelp" => "signatureHelpProvider",
            "textDocument/documentSymbol" => "documentSymbolProvider",
            "textDocument/foldingRange" => "foldingRangeProvider",
            "textDocument/semanticTokens/full" => "semanticTokensProvider",
            "textDocument/inlayHint" => "inlayHintProvider",
            "textDocument/documentHighlight" => "documentHighlightProvider",
            "textDocument/typeDefinition" => "typeDefinitionProvider",
            "textDocument/implementation" => "implementationProvider",
            "textDocument/definition" => "definitionProvider",
            "textDocument/codeAction" => "codeActionProvider",
            "textDocument/completion" => "completionProvider",
            "textDocument/hover" => "hoverProvider",
            "textDocument/references" => "referencesProvider",
            "textDocument/rename" => "renameProvider",
            "textDocument/diagnostic" => "diagnosticProvider",
            "textDocument/formatting" => "documentFormattingProvider",
            "textDocument/rangeFormatting" => "documentRangeFormattingProvider",
            _ => null
        };
        if (property is null) return true;
        if (property == "semanticTokensProvider")
        {
            if (!caps.TryGetProperty(property, out var semantic)) return false;
            return semantic.ValueKind == JsonValueKind.Object && semantic.TryGetProperty("full", out var full) && full.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.Object => true,
                _ => false
            };
        }
        if (!caps.TryGetProperty(property, out var value)) return false;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.Object;
    }

    private static bool SupportsDidSaveNotification(JsonElement capabilities)
    {
        if (!capabilities.TryGetProperty("textDocumentSync", out var sync) || sync.ValueKind != JsonValueKind.Object ||
            !sync.TryGetProperty("save", out var save))
            return false;

        return save.ValueKind == JsonValueKind.True || save.ValueKind == JsonValueKind.Object;
    }

    internal static bool SupportsCodeActionResolve(JsonElement capabilities)
    {
        if (capabilities.ValueKind != JsonValueKind.Object ||
            !capabilities.TryGetProperty("codeActionProvider", out var provider) ||
            provider.ValueKind != JsonValueKind.Object ||
            !provider.TryGetProperty("resolveProvider", out var resolveProvider))
            return false;
        return resolveProvider.ValueKind == JsonValueKind.True;
    }

    public event Action<string, JsonElement?>? OnNotification;
    public event Func<LspClient, string, JsonElement?, Task<object?>>? OnServerRequest;
    public event Action<string>? OnStderr;
    public event Action<int>? OnExit;

    public LspClient(LspConfiguration config, string workspaceRoot)
    {
        _config = config;
        _workspaceRoot = string.IsNullOrWhiteSpace(workspaceRoot)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : workspaceRoot;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_writeGate)
        {
            if (_transportError is not null) throw _transportError;
        }
        if (IsStarted) return;

        var (fileName, useCmdWrapper, cmdArgs) = ResolveProcessStartInfo();
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = ResolveWorkingDirectory(),
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = Encoding.UTF8
        };

        if (useCmdWrapper)
        {
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(cmdArgs);
            foreach (var arg in _config.Arguments)
                psi.ArgumentList.Add(ExpandPlaceholder(arg));
        }
        else
        {
            foreach (var arg in LspInstallationManager.ResolveLaunchPlan(_config, null, ResolvedExecutablePath).PrefixArgs)
                psi.ArgumentList.Add(ExpandPlaceholder(arg));
            foreach (var arg in _config.Arguments)
                psi.ArgumentList.Add(ExpandPlaceholder(arg));
        }

        foreach (var kv in _config.Env)
            psi.Environment[kv.Key] = ExpandPlaceholder(kv.Value);

        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process.Exited += (_, _) =>
        {
            var code = -1;
            try { code = _process?.HasExited == true ? _process.ExitCode : -1; } catch { }
            var wasShutdown = _shutdownRequested;
            KodoDiagnostics.LogDebug($"LSP '{_config.Command}' exited with {code}. wasShutdownRequested={wasShutdown} reason={_shutdownReason} Stderr: {_stderrBuffer}");
            TerminateTransport(new IOException($"LSP server exited ({code})"));
            OnExit?.Invoke(code);
        };

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_process.Start())
                throw new InvalidOperationException($"Failed to start LSP '{_config.Command}'");
        }
        catch (Exception ex) when (ex is not IOException and not OperationCanceledException)
        {
            KodoDiagnostics.LogDebug($"LSP start failed for '{_config.Command}'", ex);
            throw new FileNotFoundException($"Language server '{_config.Command}' could not be started. Check that it is installed and available on PATH.", ex);
        }

        _writer = new StreamWriter(_process.StandardInput.BaseStream, new UTF8Encoding(false), leaveOpen: false) { AutoFlush = false };
        _readLoop = Task.Run(() => ReadLoopAsync(_process.StandardOutput.BaseStream, _cts.Token), _cts.Token);
        _stderrLoop = Task.Run(() => StderrLoopAsync(_process.StandardError, _cts.Token), _cts.Token);

        await Task.Yield();
        if (cancellationToken.IsCancellationRequested)
        {
            var canceled = new OperationCanceledException(cancellationToken);
            TerminateTransport(canceled);
            cancellationToken.ThrowIfCancellationRequested();
        }
        KodoDiagnostics.LogDebug($"LSP '{_config.Command}' started pid={_process.Id} args=[{string.Join(" ", _config.Arguments)}] cwd={psi.WorkingDirectory}");
    }

    public JsonElement? ServerCapabilities { get; private set; }
    private Task<JsonElement?>? _initTask;
    private readonly object _initLock = new();

    public Task<JsonElement?> InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_initLock)
        {
            if (IsInitialized) return Task.FromResult<JsonElement?>(ServerCapabilities);
            if (_initTask is not null) return _initTask;
            _initTask = InitializeCoreAsync(cancellationToken);
            return _initTask;
        }
    }

    private async Task<JsonElement?> InitializeCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!IsStarted) await StartAsync(cancellationToken).ConfigureAwait(false);
            if (IsInitialized) return ServerCapabilities;

            var rootUri = new Uri(_workspaceRoot.EndsWith(Path.DirectorySeparatorChar) ? _workspaceRoot : _workspaceRoot + Path.DirectorySeparatorChar).AbsoluteUri;

            var initParams = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["processId"] = Environment.ProcessId,
                ["rootUri"] = rootUri,
                ["rootPath"] = _workspaceRoot,
                ["workspaceFolders"] = new[] { new Dictionary<string, object?>(StringComparer.Ordinal) { ["uri"] = rootUri, ["name"] = Path.GetFileName(_workspaceRoot) } },
                ["capabilities"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["general"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["positionEncodings"] = new[] { "utf-16", "utf-8", "utf-32" }
                    },
                    ["workspace"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["configuration"] = true,
                        ["workspaceFolders"] = true,
                        ["diagnostics"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["refreshSupport"] = true },
                        ["workspaceEdit"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["documentChanges"] = true,
                            ["changeAnnotationSupport"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                            {
                                ["groupsOnLabel"] = false
                            }
                        }
                    },
                    ["textDocument"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["synchronization"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["didOpen"] = true, ["didChange"] = true, ["didClose"] = true, ["willSave"] = false },
                        ["completion"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["completionItem"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["documentationFormat"] = new[] { "markdown", "plaintext" } } },
                        ["hover"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["contentFormat"] = new[] { "markdown", "plaintext" } },
                        ["signatureHelp"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["signatureInformation"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["documentationFormat"] = new[] { "markdown", "plaintext" }, ["parameterInformation"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["labelOffsetSupport"] = true } } },
                        ["definition"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["linkSupport"] = false },
                        ["typeDefinition"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["linkSupport"] = false },
                        ["implementation"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["linkSupport"] = false },
                        ["documentSymbol"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["hierarchicalDocumentSymbolSupport"] = true, ["symbolKind"] = new Dictionary<string, object?>(StringComparer.Ordinal) },
                        ["documentHighlight"] = new Dictionary<string, object?>(StringComparer.Ordinal),
                        ["references"] = new Dictionary<string, object?>(StringComparer.Ordinal),
                        ["codeAction"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["codeActionLiteralSupport"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                            {
                                ["codeActionKind"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                                {
                                    ["valueSet"] = new[]
                                    {
                                        "", "quickfix", "refactor", "refactor.extract", "refactor.inline",
                                        "refactor.rewrite", "source", "source.organizeImports", "source.fixAll"
                                    }
                                }
                            },
                            ["dataSupport"] = true,
                            ["disabledSupport"] = true,
                            ["isPreferredSupport"] = true,
                            ["resolveSupport"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                            {
                                ["properties"] = new[] { "edit" }
                            }
                        },
                        ["rename"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["prepareSupport"] = true
                        },
                        ["formatting"] = new Dictionary<string, object?>(StringComparer.Ordinal),
                        ["rangeFormatting"] = new Dictionary<string, object?>(StringComparer.Ordinal),
                        ["foldingRange"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["lineFoldingOnly"] = false },
                        ["semanticTokens"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["requests"] = new Dictionary<string, object?> { ["range"] = true, ["full"] = new Dictionary<string, object?> { ["delta"] = true } },
                            ["tokenTypes"] = new[] { "namespace", "type", "class", "enum", "interface", "struct", "typeParameter", "parameter", "variable", "property", "enumMember", "event", "function", "method", "macro", "keyword", "modifier", "comment", "string", "number", "regexp", "operator", "decorator" },
                            ["tokenModifiers"] = new[] { "declaration", "definition", "readonly", "static", "deprecated", "abstract", "async", "modification", "documentation", "defaultLibrary" },
                            ["formats"] = new[] { "relative" }
                        },
                        ["inlayHint"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["resolveSupport"] = new Dictionary<string, object?> { ["properties"] = new[] { "tooltip", "textEdits" } } },
                        ["diagnostic"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["dynamicRegistration"] = true, ["relatedDocumentSupport"] = true },
                        ["publishDiagnostics"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["relatedInformation"] = true }
                    }
                },
                ["clientInfo"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "Kodo", ["version"] = KodoDiagnostics.AppVersion },
                ["initializationOptions"] = _config.InitializationOptions?.Clone() is JsonElement je ? JsonSerializer.Deserialize<object>(je.GetRawText()) : null,
                ["trace"] = "off"
            };

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            JsonElement? result;
            try
            {
                result = await SendRequestAsync("initialize", initParams, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                KodoDiagnostics.LogDebug($"LSP '{_config.Command}' initialize timed out after 10s");
                throw new TimeoutException($"Language server '{_config.Command}' did not respond to initialize within 10s");
            }
            if (result.HasValue && result.Value.ValueKind == JsonValueKind.Object)
            {
                if (result.Value.TryGetProperty("positionEncoding", out var encoding) && encoding.ValueKind == JsonValueKind.String)
                {
                    _positionEncoding = encoding.GetString() ?? "utf-16";
                }
                else
                {
                    _positionEncoding = "utf-16";
                }

                if (result.Value.TryGetProperty("capabilities", out var caps))
                {
                    ServerCapabilities = caps.Clone();
                    if (caps.TryGetProperty("semanticTokensProvider", out var semanticProvider) && semanticProvider.ValueKind == JsonValueKind.Object &&
                        semanticProvider.TryGetProperty("legend", out var legend) && legend.TryGetProperty("tokenTypes", out var tokenTypes) && tokenTypes.ValueKind == JsonValueKind.Array)
                        SemanticTokenTypes = tokenTypes.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? string.Empty).ToArray();
                }
            }

            await SendNotificationAsync("initialized", new Dictionary<string, object?>(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);
            IsInitialized = true;
            KodoDiagnostics.LogDebug($"LSP '{_config.Command}' initialized. Server caps: {LspProtocol.Preview(ServerCapabilities?.GetRawText() ?? "<none>")}");
            return result;
        }
        catch (OperationCanceledException)
        {
            lock (_initLock) _initTask = null;
            throw;
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
                KodoDiagnostics.LogDebug($"LSP '{_config.Command}' initialization failed", ex);
            lock (_initLock) _initTask = null;
            if (ex is FileNotFoundException or TimeoutException or InvalidOperationException or IOException)
                throw;
            throw new InvalidOperationException($"LSP '{_config.Command}' initialization failed: {ex.Message}", ex);
        }
    }

    public async Task<JsonElement?> SendRequestAsync(string method, object? @params, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = new JsonRpcId(null, Interlocked.Increment(ref _nextId), false);
        var traceClock = Stopwatch.StartNew();
        if (TraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "request", $"method={method} id={id.NumericValue} state=sent");
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task write;
        lock (_writeGate)
        {
            if (_transportError is not null) throw _transportError;
            if (!_pending.TryAdd(id, tcs)) throw new InvalidOperationException($"Duplicate LSP request id '{id.NumericValue}'");
            write = EnqueueWriteAsync(() =>
            {
                var json = LspProtocol.CreateRequest((int)id.NumericValue, method, @params);
                if (KodoDiagnostics.VerboseLoggingEnabled)
                {
                    try
                    {
                        var preview = json.Length > 800 ? json.Substring(0, 800) + "..." : json;
                        KodoDiagnostics.LogDebug($"LSP request id={id.NumericValue} method={method} json={preview}");
                    }
                    catch { }
                }
                return json;
            }, CancellationToken.None);
        }

        using var registration = RegisterRequestCancellation(id, tcs, write, cancellationToken);
        try
        {
            await write.ConfigureAwait(false);
            var response = await tcs.Task.ConfigureAwait(false);
            return response.ValueKind == JsonValueKind.Undefined ? null : response;
        }
        finally
        {
            if (_pending.TryGetValue(id, out var pending) && ReferenceEquals(pending, tcs)) _pending.TryRemove(id, out _);
            tcs.TrySetCanceled();
            if (tcs.Task.IsFaulted) _ = tcs.Task.Exception;
            if (TraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "request", $"method={method} id={id.NumericValue} state=finished elapsedMs={traceClock.ElapsedMilliseconds}");
        }
    }

    private async Task<JsonElement?> SendRequestAsync(string method, object? @params, JsonElement requestId, CancellationToken cancellationToken)
    {
        if (!JsonRpcId.TryCreate(requestId, out var id)) return null;
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, tcs)) throw new InvalidOperationException($"Duplicate LSP request id '{requestId.GetRawText()}'");
        Task write;
        try
        {
            lock (_writeGate)
            {
                if (_transportError is not null) throw _transportError;
                write = EnqueueWriteAsync(() => LspProtocol.CreateRequest(requestId, method, @params), CancellationToken.None);
            }
        }
        catch { _pending.TryRemove(id, out _); throw; }
        using var registration = RegisterRequestCancellation(id, tcs, write, cancellationToken);
        try
        {
            await write.ConfigureAwait(false);
            var response = await tcs.Task.ConfigureAwait(false);
            return response.ValueKind == JsonValueKind.Undefined ? null : response;
        }
        finally
        {
            if (_pending.TryGetValue(id, out var pending) && ReferenceEquals(pending, tcs)) _pending.TryRemove(id, out _);
            tcs.TrySetCanceled();
            if (tcs.Task.IsFaulted) _ = tcs.Task.Exception;
        }
    }

    private CancellationTokenRegistration RegisterRequestCancellation(JsonRpcId id, TaskCompletionSource<JsonElement> completion, Task write, CancellationToken cancellationToken) =>
        cancellationToken.Register(() =>
        {
            if (!completion.TrySetCanceled(cancellationToken)) return;
            _ = write.ContinueWith(async completed =>
            {
                if (completed.Status != TaskStatus.RanToCompletion) return;
                var requestId = id.IsString ? (object?)id.StringValue : id.NumericValue;
                try
                {
                    await SendNotificationAsync("$/cancelRequest", new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = requestId
                    }).ConfigureAwait(false);
                }
                catch { }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
        });

    public Task SendNotificationAsync(string method, object? @params, CancellationToken cancellationToken = default)
    {
        return EnqueueWriteAsync(() => LspProtocol.CreateNotification(method, @params), cancellationToken);
    }

    private async Task SendResponseAsync(JsonElement id, object? result)
    {
        try
        {
            await EnqueueWriteAsync(() => LspProtocol.CreateResponse(id, result), CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
    }

    private Task EnqueueWriteAsync(Func<string> serialize, CancellationToken cancellationToken)
    {
        lock (_writeGate)
        {
            if (_transportError is not null) return Task.FromException(_transportError);
            if (_writer is null)
                return Task.FromException(new IOException("LSP server not running"));
            if (cancellationToken.IsCancellationRequested) return Task.FromCanceled(cancellationToken);
            var item = new PendingWrite { Serialize = serialize, CancellationToken = cancellationToken };
            _writes.Add(item);
            _writeTail = _writeTail.ContinueWith(_ => WriteFrameAsync(item), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            return AwaitWriteAsync(item);
        }
    }

    private async Task AwaitWriteAsync(PendingWrite item)
    {
        using var registration = item.CancellationToken.Register(() =>
        {
            lock (_writeGate)
            {
                if (item.Completion.Task.IsCompleted || _transportError is not null) return;
                item.Completion.TrySetCanceled(item.CancellationToken);
                _writes.Remove(item);
                if (item.Writing)
                    TerminateTransport(new IOException("LSP frame write canceled; transport closed"));
            }
        });
        await item.Completion.Task.ConfigureAwait(false);
    }

    private async Task WriteFrameAsync(PendingWrite item)
    {
        var traceClock = Stopwatch.StartNew();
        if (TraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "write", "state=start");
        try
        {
            lock (_writeGate)
            {
                if (item.Completion.Task.IsCompleted || _transportError is not null) return;
            }
            var frame = LspProtocol.Frame(item.Serialize());
            StreamWriter writer;
            lock (_writeGate)
            {
                if (item.Completion.Task.IsCompleted || _transportError is not null) return;
                item.CancellationToken.ThrowIfCancellationRequested();
                writer = _writer!;
                item.Writing = true;
            }
            using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(item.CancellationToken);
            writeTimeout.CancelAfter(WriteTimeout);
            await writer.WriteAsync(frame.AsMemory(), writeTimeout.Token).ConfigureAwait(false);
            await writer.FlushAsync(writeTimeout.Token).ConfigureAwait(false);
            lock (_writeGate)
            {
                item.Writing = false;
                item.Completion.TrySetResult(true);
            }
            if (TraceEnabled) KodoDiagnostics.ReportRuntimeMetric("lsp-trace", "write", $"state=done elapsedMs={traceClock.ElapsedMilliseconds}");
        }
        catch (OperationCanceledException) when (item.CancellationToken.IsCancellationRequested)
        {
            lock (_writeGate)
            {
                item.Completion.TrySetCanceled(item.CancellationToken);
                var writing = item.Writing;
                item.Writing = false;
                if (writing)
                    TerminateTransport(new IOException("LSP frame write canceled; transport closed"));
            }
        }
        catch (Exception ex)
        {
            var error = ex is OperationCanceledException && !item.CancellationToken.IsCancellationRequested
                ? new TimeoutException("LSP frame write timed out; transport closed")
                : ex;
            lock (_writeGate)
            {
                item.Completion.TrySetException(error);
                var writing = item.Writing;
                item.Writing = false;
                if (writing) TerminateTransport(error);
            }
        }
        finally
        {
            lock (_writeGate) _writes.Remove(item);
        }
    }

    private void TerminateTransport(Exception error)
    {
        lock (_writeGate)
        {
            if (_transportError is not null) return;
            _transportError = error;
            foreach (var item in _writes) item.Completion.TrySetException(error);
            _writes.Clear();
            foreach (var kv in _pending)
                if (_pending.TryRemove(kv.Key, out var pending)) pending.TrySetException(error);
            var writer = _writer;
            var process = _process;
            var tail = _writeTail;
            _writer = null;
            _ = Task.Run(async () =>
            {
                try { _cts.Cancel(); } catch { }
                try
                {
                    if (process is not null && !process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch { }
                try { writer?.BaseStream.Dispose(); } catch { }
                try { await tail.ConfigureAwait(false); } catch { }
                try { writer?.Dispose(); } catch { }
                try { process?.Dispose(); } catch { }
                _cts.Dispose();
            });
        }
    }

    public async Task ShutdownAsync(string reason = "unknown")
    {
        if (!IsStarted) return;
        _shutdownRequested = true;
        _shutdownReason = reason;
        if (KodoDiagnostics.VerboseLoggingEnabled)
        {
            var stack = Environment.StackTrace.Split('\n').Take(8).Select(s => s.Trim()).Where(s => s.Contains("Kodo.")).Take(3);
            KodoDiagnostics.LogDebug($"LSP shutdown requested reason={reason} command={_config.Command} pid={_process?.Id} stack={string.Join(" | ", stack)}");
        }
        else
        {
            KodoDiagnostics.LogDebug($"LSP shutdown requested reason={reason} command={_config.Command} pid={_process?.Id}");
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await SendRequestAsync("shutdown", null, cts.Token).ConfigureAwait(false);
            await SendNotificationAsync("exit", null, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) { KodoDiagnostics.LogDebug($"LSP shutdown failed reason={reason}", ex); }

        try
        {
            _cts.Cancel();
            if (_process is not null && !_process.HasExited)
            {
                if (!_process.WaitForExit(1000))
                    _process.Kill(entireProcessTree: true);
            }
        }
        catch { }
    }

    private async Task ReadLoopAsync(Stream stdout, CancellationToken ct)
    {
        stdout = new BufferedStream(stdout, 32768);
        var headerLines = new List<string>(4);
        var buffer = new byte[8192];
        using var headerAccum = new System.IO.MemoryStream(512);
        var bodyBuffer = Array.Empty<byte>();
        try
        {
            while (!ct.IsCancellationRequested && _process?.HasExited == false)
            {
                headerLines.Clear();
                var contentLength = -1;
                while (true)
                {
                    var headerEnd = FindHeaderEnd(headerAccum.GetBuffer(), (int)headerAccum.Length, out var headerEndLength);
                    if (headerEnd >= 0)
                    {
                        var headerPart = Encoding.ASCII.GetString(headerAccum.GetBuffer(), 0, headerEnd);
                        var lines = headerPart.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                        foreach (var line in lines)
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            headerLines.Add(line);
                            if (LspProtocol.TryParseContentLength(line, out var len)) contentLength = len;
                        }
                        var headerBytesLen = headerEnd + headerEndLength;
                        var remainingInAccum = (int)headerAccum.Length - headerBytesLen;
                        if (contentLength < 0)
                        {
                            KodoDiagnostics.LogDebug($"LSP missing Content-Length headers: {string.Join("|", headerLines)}");
                            throw new InvalidDataException("LSP frame has no valid Content-Length header");
                        }
                        if (contentLength == 0) { RemovePrefix(headerAccum, headerBytesLen); continue; }
                        if (contentLength > 64 * 1024 * 1024)
                        {
                            KodoDiagnostics.LogDebug($"LSP message too large: {contentLength}");
                            throw new InvalidDataException($"LSP message too large: {contentLength}");
                        }
                        if (bodyBuffer.Length < contentLength) bodyBuffer = new byte[contentLength];
                        int bodyOffset = 0;
                        var copy = Math.Min(remainingInAccum, contentLength);
                        if (copy > 0) Buffer.BlockCopy(headerAccum.GetBuffer(), headerBytesLen, bodyBuffer, 0, copy);
                        bodyOffset = copy;
                        var leftover = remainingInAccum - copy;
                        if (leftover > 0) Buffer.BlockCopy(headerAccum.GetBuffer(), headerBytesLen + copy, headerAccum.GetBuffer(), 0, leftover);
                        headerAccum.SetLength(leftover);
                        headerAccum.Position = leftover;
                        while (bodyOffset < contentLength)
                        {
                            var r = await stdout.ReadAsync(bodyBuffer, bodyOffset, contentLength - bodyOffset, ct).ConfigureAwait(false);
                            if (r == 0) return; bodyOffset += r;
                        }
                        HandleMessageBytes(bodyBuffer, contentLength);
                        continue;
                    }
                    if (headerAccum.Length > 8192)
                        throw new InvalidDataException("LSP header exceeds 8192 bytes");
                    var read = await stdout.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                    if (read == 0) return;
                    headerAccum.Write(buffer, 0, read);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { KodoDiagnostics.LogDebug("LSP read loop failed", ex); }
        finally { TerminateTransport(new System.IO.EndOfStreamException("LSP server stdout closed")); }
    }

    private static int FindHeaderEnd(byte[] bytes, int length, out int endLength)
    {
        for (var index = 0; index < length; index++)
        {
            if (index + 3 < length && bytes[index] == 13 && bytes[index + 1] == 10 && bytes[index + 2] == 13 && bytes[index + 3] == 10)
            {
                endLength = 4;
                return index;
            }
            if (index + 1 < length && bytes[index] == 10 && bytes[index + 1] == 10)
            {
                endLength = 2;
                return index;
            }
        }
        endLength = 0;
        return -1;
    }

    private static void RemovePrefix(MemoryStream stream, int length)
    {
        var remaining = (int)stream.Length - length;
        if (remaining > 0) Buffer.BlockCopy(stream.GetBuffer(), length, stream.GetBuffer(), 0, remaining);
        stream.SetLength(remaining);
        stream.Position = remaining;
    }

    private void HandleMessageBytes(byte[] bytes, int length)
    {
        System.Text.Json.JsonDocument doc;
        try
        {
            doc = System.Text.Json.JsonDocument.Parse(new ReadOnlyMemory<byte>(bytes, 0, length));
        }
        catch (Exception ex)
        {
            if (KodoDiagnostics.VerboseLoggingEnabled || ErrorLoggingEnabled)
            {
                string preview;
                try { preview = LspProtocol.Preview(Encoding.UTF8.GetString(bytes, 0, length)); }
                catch { preview = "<undecodable>"; }
                KodoDiagnostics.LogDebug($"LSP invalid JSON: {preview}", ex);
            }
            return;
        }
        using (doc)
        {
            var root = doc.RootElement;
            JsonRpcId rpcId = default;
            var hasId = false;
            string? method = null;
            try
            {
                if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind != JsonValueKind.Null)
                {
                    if (idEl.ValueKind is JsonValueKind.Number or JsonValueKind.String)
                        hasId = JsonRpcId.TryCreate(idEl, out rpcId);
                }
                if (root.TryGetProperty("method", out var mEl)) method = mEl.GetString();
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug("LSP message shape invalid", ex);
                return;
            }
            if (hasId && method is null)
            {
                if (KodoDiagnostics.VerboseLoggingEnabled)
                {
                    try
                    {
                        var preview = length > 800 ? Encoding.UTF8.GetString(bytes, 0, 800) + "..." : Encoding.UTF8.GetString(bytes, 0, length);
                        KodoDiagnostics.LogDebug($"LSP response id={(rpcId.IsString ? rpcId.StringValue : rpcId.NumericValue)} json={preview}");
                    }
                    catch { }
                }
                if (!_pending.TryRemove(rpcId, out var pending)) return;
                if (pending.Task.IsCanceled) return;
                try
                {
                    if (root.TryGetProperty("error", out var err) && err.ValueKind != JsonValueKind.Null)
                    {
                        pending.TrySetException(new InvalidOperationException($"LSP error {err.GetRawText()}"));
                        return;
                    }
                    if (root.TryGetProperty("result", out var res))
                        pending.TrySetResult(res.Clone());
                    else
                        pending.TrySetResult(default);
                }
                catch (Exception ex) { pending.TrySetException(ex); }
                return;
            }
            if (method is not null)
            {
                if (method is "client/registerCapability" or "client/unregisterCapability")
                    UpdateRegisteredCapabilities(method, root);
                if (hasId)
                {
                    if (root.TryGetProperty("id", out var serverId))
                        _ = HandleServerRequestAsync(method, root, serverId.Clone());
                }

                JsonElement? @params = null;
                if (root.TryGetProperty("params", out var p)) @params = p;
                OnNotification?.Invoke(method, @params);
            }
        }
    }
    private static bool ErrorLoggingEnabled => KodoDiagnostics.VerboseLoggingEnabled;

    private async Task HandleServerRequestAsync(string method, JsonElement root, JsonElement id)
    {
        object? result = null;
        try
        {
            if (method == "workspace/configuration")
            {
                var reqText = root.GetRawText();
                KodoDiagnostics.LogDebug($"LSP workspace/configuration request: {reqText.Substring(0, Math.Min(500, reqText.Length))}");
                result = HandleWorkspaceConfiguration(root);
                try { KodoDiagnostics.LogDebug($"LSP workspace/configuration response: {LspProtocol.Preview(JsonSerializer.Serialize(result), 500)}"); } catch { }
            }
            else if (method == "workspace/workspaceFolders")
            {
                var rootUri = new Uri(_workspaceRoot.EndsWith(Path.DirectorySeparatorChar) ? _workspaceRoot : _workspaceRoot + Path.DirectorySeparatorChar).AbsoluteUri;
                result = new[] { new Dictionary<string, object?>(StringComparer.Ordinal) { ["uri"] = rootUri, ["name"] = Path.GetFileName(_workspaceRoot) } };
            }
            else if (method == "window/showMessage" || method == "window/logMessage")
            {
                if (KodoDiagnostics.VerboseLoggingEnabled && root.TryGetProperty("params", out var messageParams))
                    KodoDiagnostics.LogDebug($"LSP {method}: {LspProtocol.Preview(messageParams.GetRawText())}");
            }
            else if (OnServerRequest is { } requestHandlers)
            {
                JsonElement? parameters = root.TryGetProperty("params", out var requestParams) ? requestParams.Clone() : null;
                foreach (Func<LspClient, string, JsonElement?, Task<object?>> handler in requestHandlers.GetInvocationList())
                    result = await handler(this, method, parameters).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { KodoDiagnostics.LogDebug($"LSP server request {method} failed", ex); }
        await SendResponseAsync(id, result).ConfigureAwait(false);
    }

    private void UpdateRegisteredCapabilities(string method, JsonElement root)
    {
        try
        {
            if (!root.TryGetProperty("params", out var parameters)) return;
            lock (_capabilityGate)
            {
                if (method == "client/registerCapability" && parameters.TryGetProperty("registrations", out var registrations) && registrations.ValueKind == JsonValueKind.Array)
                {
                    foreach (var registration in registrations.EnumerateArray())
                    {
                        if (!registration.TryGetProperty("id", out var id) || !registration.TryGetProperty("method", out var capabilityMethod)) continue;
                        _registeredCapabilities[id.ToString()] = capabilityMethod.GetString() ?? string.Empty;
                    }
                }
                else if (method == "client/unregisterCapability")
                {
                    var key = parameters.TryGetProperty("unregisterations", out var misspelled) ? "unregisterations" : "unregistrations";
                    if (!parameters.TryGetProperty(key, out var unregistrations) || unregistrations.ValueKind != JsonValueKind.Array) return;
                    foreach (var unregistration in unregistrations.EnumerateArray())
                        if (unregistration.TryGetProperty("id", out var id)) _registeredCapabilities.Remove(id.ToString());
                }
            }
        }
        catch (Exception ex) { KodoDiagnostics.LogDebug("LSP dynamic capability update failed", ex); }
    }

    private object? HandleWorkspaceConfiguration(JsonElement root)
    {
        try
        {
            if (!root.TryGetProperty("params", out var parms) || !parms.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return Array.Empty<object>();

            var results = new List<object?>();
            foreach (var item in items.EnumerateArray())
            {
                var section = item.TryGetProperty("section", out var sec) ? sec.GetString() : null;
                if (!string.IsNullOrWhiteSpace(section) && _config.InitializationOptions is JsonElement initOpts && initOpts.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetSection(initOpts, section, out var sectionValue))
                    {
                        try { results.Add(JsonSerializer.Deserialize<object>(sectionValue.GetRawText())); continue; }
                        catch { }
                    }
                    if (section == "python" && initOpts.TryGetProperty("python", out var py))
                    {
                        try { results.Add(JsonSerializer.Deserialize<object>(py.GetRawText())); continue; }
                        catch { }
                    }
                }
                if (!string.IsNullOrWhiteSpace(section) && _config.InitializationOptions is JsonElement initOptsCheck && initOptsCheck.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetSection(initOptsCheck, section, out var directValue))
                    {
                        try
                        {
                            var obj = JsonSerializer.Deserialize<object>(directValue.GetRawText());
                            results.Add(obj);
                            continue;
                        }
                        catch { }
                    }
                    if (section == "python" && initOptsCheck.TryGetProperty("python", out var py))
                    {
                        try { results.Add(JsonSerializer.Deserialize<object>(py.GetRawText())); continue; }
                        catch { }
                    }
                    if (section == "pyright" && initOptsCheck.TryGetProperty("pyright", out var pr))
                    {
                        try { results.Add(JsonSerializer.Deserialize<object>(pr.GetRawText())); continue; }
                        catch { }
                    }
                }
                if (!string.IsNullOrWhiteSpace(section))
                {
                    var lower = section.ToLowerInvariant();
                    if (lower == "python" || lower == "python.analysis" || lower == "pyright")
                    {
                        if (_config.InitializationOptions is JsonElement init2 && init2.ValueKind == JsonValueKind.Object)
                        {
                            JsonElement analysisEl = default;
                            bool hasAnalysis = false;
                            if (init2.TryGetProperty("python", out var py2) && py2.ValueKind == JsonValueKind.Object && py2.TryGetProperty("analysis", out analysisEl))
                                hasAnalysis = true;
                            else if (TryGetSection(init2, section, out var secVal) && secVal.ValueKind == JsonValueKind.Object)
                            {
                                analysisEl = secVal;
                                hasAnalysis = true;
                            }
                            if (hasAnalysis)
                            {
                                try
                                {
                                    var obj = JsonSerializer.Deserialize<object>(analysisEl.GetRawText());
                                    if (section == "python" && lower == "python" && analysisEl.ValueKind == JsonValueKind.Object && !analysisEl.TryGetProperty("analysis", out _))
                                    {
                                        results.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["analysis"] = obj });
                                    }
                                    else
                                    {
                                        results.Add(obj);
                                    }
                                    continue;
                                }
                                catch { }
                            }
                        }
                    }
                }
                results.Add(new Dictionary<string, object?>(StringComparer.Ordinal));
            }
            return results.ToArray();
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug($"HandleWorkspaceConfiguration failed: {ex.Message}");
            return Array.Empty<object>();
        }
    }

    private static bool TryGetSection(JsonElement root, string section, out JsonElement value)
    {
        value = default;
        var parts = section.Split('.');
        var current = root;
        foreach (var part in parts)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out var next))
                return false;
            current = next;
        }
        value = current;
        return true;
    }

    private async Task StderrLoopAsync(StreamReader stderr, CancellationToken ct)
    {
        try
        {
            var buf = new char[1024];
            while (!ct.IsCancellationRequested && _process?.HasExited == false)
            {
                var read = await stderr.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                if (read == 0) { await Task.Delay(100, ct).ConfigureAwait(false); continue; }
                var text = new string(buf, 0, read);
                lock (_stderrBuffer) { _stderrBuffer.Append(text); if (_stderrBuffer.Length > 8192) _stderrBuffer.Remove(0, _stderrBuffer.Length - 8192); }
                OnStderr?.Invoke(text);
                var loggedChars = Interlocked.Add(ref _stderrLoggedChars, text.Length);
                if (loggedChars <= 8192)
                {
                    if (KodoDiagnostics.VerboseLoggingEnabled)
                        KodoDiagnostics.LogDebug($"LSP stderr [{_config.Command}]: {LspProtocol.Preview(text.Trim(), 1000)}");
                }
                else if (loggedChars - text.Length < 8192 && Interlocked.Exchange(ref _stderrTruncationLogged, 1) == 0)
                    KodoDiagnostics.LogDebug($"LSP stderr [{_config.Command}] logging truncated after 8192 characters.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { KodoDiagnostics.LogDebug("LSP stderr loop failed", ex); }
    }

    private (string fileName, bool useCmdWrapper, string cmdArgs) ResolveProcessStartInfo()
    {
        var plan = LspInstallationManager.ResolveLaunchPlan(_config, null, ResolvedExecutablePath);

        if (plan.PrefixArgs.Count > 0)
            return (plan.FileName, false, string.Empty);

        var command = plan.FileName;
        var isCmdScript = command.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                          command.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
        {
            if (isCmdScript)
            {
                var cmdExe = Environment.GetEnvironmentVariable("ComSpec");
                if (string.IsNullOrWhiteSpace(cmdExe) || !File.Exists(cmdExe))
                    cmdExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
                if (!File.Exists(cmdExe))
                    cmdExe = "cmd.exe";
                return (cmdExe, true, command);
            }
            return (command, false, string.Empty);
        }
        if (isCmdScript)
            return (command[..^4], false, string.Empty);
        return (command, false, string.Empty);
    }

    private string ResolveWorkingDirectory()
    {
        var raw = _config.WorkingDirectory;
        if (string.IsNullOrWhiteSpace(raw)) return _workspaceRoot;
        var expanded = ExpandPlaceholder(raw);
        return Directory.Exists(expanded) ? expanded : _workspaceRoot;
    }

    private string ExpandPlaceholder(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value.Replace("{workspace}", _workspaceRoot, StringComparison.OrdinalIgnoreCase)
                    .Replace("{workspaceFolder}", _workspaceRoot, StringComparison.OrdinalIgnoreCase)
                    .Replace("{root}", _workspaceRoot, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        lock (_writeGate)
        {
            if (_disposed) return;
            _disposed = true;
            TerminateTransport(new ObjectDisposedException(nameof(LspClient)));
        }
    }
}
