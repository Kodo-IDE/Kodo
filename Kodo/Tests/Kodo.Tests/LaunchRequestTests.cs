// Licensed under the GNU GPL-v3.0
using Kodo.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Kodo.Tests;

public sealed class LaunchRequestParserTests
{
    [Fact]
    public void EmptyArguments_ProduceAnEmptyDefaultRequest()
    {
        var result = LaunchRequestParser.Parse([]);

        Assert.True(result.Success);
        Assert.NotNull(result.Request);
        Assert.Empty(result.Request!.FilePaths);
        Assert.Empty(result.Request.FolderPaths);
        Assert.Equal(LaunchWindowIntent.Default, result.Request.WindowIntent);
        Assert.False(result.Options.Relaunch);
        Assert.False(result.Options.ResetKodo);
        Assert.False(result.Options.SafeMode);
    }

    [Fact]
    public void RelativeFile_ResolvesAgainstCallerWorkingDirectory()
    {
        using var temp = new TempDirectory();
        temp.Write("notes.txt", "text");

        var result = LaunchRequestParser.Parse(["notes.txt"], temp.Path);

        Assert.True(result.Success);
        Assert.Equal([Path.GetFullPath(temp.Combine("notes.txt"))], result.Request!.FilePaths);
        Assert.Empty(result.Request.FolderPaths);
        Assert.Equal(Path.GetFullPath(temp.Path), result.Request.WorkingDirectory);
    }

    [Fact]
    public void ExistingDirectory_IsClassifiedAsFolder()
    {
        using var temp = new TempDirectory();

        var result = LaunchRequestParser.Parse(["."], temp.Path);

        Assert.True(result.Success);
        Assert.Equal([Path.GetFullPath(temp.Path)], result.Request!.FolderPaths);
        Assert.Empty(result.Request.FilePaths);
    }

    [Fact]
    public void MultipleFiles_AreAllPreservedInOrder()
    {
        using var temp = new TempDirectory();
        var first = temp.Write("first.txt", "a");
        var second = temp.Write("second.txt", "b");

        var result = LaunchRequestParser.Parse(["first.txt", "second.txt"], temp.Path);

        Assert.True(result.Success);
        Assert.Equal([Path.GetFullPath(first), Path.GetFullPath(second)], result.Request!.FilePaths);
    }

    [Fact]
    public void PathsWithSpacesUnicodeAndOptionLikeNames_AreHandled()
    {
        using var temp = new TempDirectory();
        var spaced = temp.Write("my file ünïcode.txt", "a");
        var optionLike = temp.Write("--goto", "b");
        var leadingDash = temp.Write("-leading.txt", "c");

        var result = LaunchRequestParser.Parse(["--", "my file ünïcode.txt", "--goto", "-leading.txt"], temp.Path);

        Assert.True(result.Success);
        Assert.Equal(
            [Path.GetFullPath(spaced), Path.GetFullPath(optionLike), Path.GetFullPath(leadingDash)],
            result.Request!.FilePaths);
    }

    [Fact]
    public void PathBeginningWithDash_RequiresSeparator()
    {
        using var temp = new TempDirectory();
        temp.Write("-file.txt", "a");

        var rejected = LaunchRequestParser.Parse(["-file.txt"], temp.Path);
        var accepted = LaunchRequestParser.Parse(["--", "-file.txt"], temp.Path);

        Assert.False(rejected.Success);
        Assert.Equal("unsupported-option", rejected.ErrorCode);
        Assert.True(accepted.Success);
        Assert.Single(accepted.Request!.FilePaths);
    }

    [Fact]
    public void WindowIntentFlags_AreParsedAndConflictsAreRejected()
    {
        using var temp = new TempDirectory();
        temp.Write("file.txt", "a");

        var newWindow = LaunchRequestParser.Parse(["--new-window", "file.txt"], temp.Path);
        var reuseWindow = LaunchRequestParser.Parse(["--reuse-window", "file.txt"], temp.Path);
        var conflict = LaunchRequestParser.Parse(["--new-window", "--reuse-window", "file.txt"], temp.Path);

        Assert.Equal(LaunchWindowIntent.NewWindow, newWindow.Request!.WindowIntent);
        Assert.Equal(LaunchWindowIntent.ReuseWindow, reuseWindow.Request!.WindowIntent);
        Assert.False(conflict.Success);
        Assert.Equal("conflicting-window-intent", conflict.ErrorCode);
    }

    [Fact]
    public void StartupOnlyFlags_AreNotTreatedAsPaths()
    {
        using var temp = new TempDirectory();
        temp.Write("file.txt", "a");

        var result = LaunchRequestParser.Parse(["--relaunch", "--safe-mode", "--reset-kodo", "file.txt"], temp.Path);

        Assert.True(result.Success);
        Assert.True(result.Options.Relaunch);
        Assert.True(result.Options.SafeMode);
        Assert.True(result.Options.ResetKodo);
        Assert.Equal([Path.GetFullPath(temp.Combine("file.txt"))], result.Request!.FilePaths);
    }

    [Fact]
    public void UnknownOption_IsRejectedInsteadOfBecomingAPath()
    {
        var result = LaunchRequestParser.Parse(["--unknown", "file.txt"]);

        Assert.False(result.Success);
        Assert.Equal("unsupported-option", result.ErrorCode);
    }

    [Fact]
    public void GotoTarget_ParsesLineColumnAndAddsFile()
    {
        using var temp = new TempDirectory();
        var file = temp.Write("program.cs", "code");

        var result = LaunchRequestParser.Parse(["--goto", "program.cs:12:3"], temp.Path);

        Assert.True(result.Success);
        Assert.NotNull(result.Request!.GoTo);
        Assert.Equal(Path.GetFullPath(file), result.Request.GoTo!.FilePath);
        Assert.Equal(12, result.Request.GoTo.Line);
        Assert.Equal(3, result.Request.GoTo.Column);
        Assert.Contains(Path.GetFullPath(file), result.Request.FilePaths);
    }

    [Fact]
    public void GotoTarget_SupportsEqualsFormAndLineOnly()
    {
        using var temp = new TempDirectory();
        var file = temp.Write("program.cs", "code");

        var result = LaunchRequestParser.Parse(["--goto=program.cs:7"], temp.Path);

        Assert.True(result.Success);
        Assert.Equal(Path.GetFullPath(file), result.Request!.GoTo!.FilePath);
        Assert.Equal(7, result.Request.GoTo.Line);
        Assert.Equal(1, result.Request.GoTo.Column);
    }

    [Fact]
    public void GotoOption_ConsumesValueThatLooksLikeOption()
    {
        using var temp = new TempDirectory();
        temp.Write("-dash.cs", "code");

        var result = LaunchRequestParser.Parse(["--goto", "-dash.cs:5"], temp.Path);

        Assert.True(result.Success);
        Assert.Equal(Path.GetFullPath(temp.Combine("-dash.cs")), result.Request!.GoTo!.FilePath);
        Assert.Equal(5, result.Request.GoTo.Line);
    }

    [Theory]
    [InlineData("--goto")]
    [InlineData("--goto=program.cs")]
    [InlineData("--goto=program.cs:0")]
    [InlineData("--goto=:5")]
    public void InvalidGotoArguments_AreRejected(string argument)
    {
        using var temp = new TempDirectory();

        var args = argument == "--goto" ? new[] { "--goto" } : new[] { argument };
        var result = LaunchRequestParser.Parse(args, temp.Path);

        Assert.False(result.Success);
    }
}

public sealed class LaunchRequestSerializationTests
{
    [Fact]
    public void StructuredRequest_RoundTripsThroughJson()
    {
        var request = new LaunchRequest
        {
            RequestId = "request-42",
            FilePaths = [@"C:\work\a.txt", @"C:\work\b.txt"],
            FolderPaths = [@"C:\work\project"],
            WindowIntent = LaunchWindowIntent.ReuseWindow,
            GoTo = new LaunchGoToTarget { FilePath = @"C:\work\a.txt", Line = 9, Column = 4 },
            WorkingDirectory = @"C:\work",
            CreatedUtc = new DateTime(2026, 6, 2, 9, 0, 0, DateTimeKind.Utc),
        };

        var payload = LaunchRequestSerializer.Serialize(request);
        var parsed = LaunchRequestSerializer.Deserialize(payload);

        Assert.True(parsed.Success);
        var result = parsed.Request!;
        Assert.Equal("request-42", result.RequestId);
        Assert.Equal(request.FilePaths, result.FilePaths);
        Assert.Equal(request.FolderPaths, result.FolderPaths);
        Assert.Equal(LaunchWindowIntent.ReuseWindow, result.WindowIntent);
        Assert.Equal(9, result.GoTo!.Line);
        Assert.Equal(4, result.GoTo.Column);
        Assert.Equal(request.WorkingDirectory, result.WorkingDirectory);
    }

    [Theory]
    [InlineData("", "empty-request")]
    [InlineData("not json", "malformed-json")]
    [InlineData("{}", "malformed-json")]
    [InlineData("[]", "malformed-json")]
    public void EmptyOrMalformedPayload_IsRejected(string payload, string expectedCode)
    {
        var result = LaunchRequestSerializer.Deserialize(payload);

        Assert.False(result.Success);
        Assert.Equal(expectedCode, result.ErrorCode);
    }

    [Fact]
    public void UnsupportedProtocolAndVersion_AreRejected()
    {
        var wrongProtocol = """{"protocol":"other","version":1,"requestId":"a"}""";
        var wrongVersion = """{"protocol":"kodo-launch","version":99,"requestId":"a"}""";

        Assert.Equal("unsupported-protocol", LaunchRequestSerializer.Deserialize(wrongProtocol).ErrorCode);
        Assert.Equal("unsupported-version", LaunchRequestSerializer.Deserialize(wrongVersion).ErrorCode);
    }

    [Fact]
    public void RelativeAndBlankPaths_AreRejected()
    {
        var relative = """{"protocol":"kodo-launch","version":1,"requestId":"a","filePaths":["relative.txt"]}""";
        var blank = """{"protocol":"kodo-launch","version":1,"requestId":"a","folderPaths":[""]}""";

        Assert.Equal("invalid-path", LaunchRequestSerializer.Deserialize(relative).ErrorCode);
        Assert.Equal("invalid-path", LaunchRequestSerializer.Deserialize(blank).ErrorCode);
    }

    [Fact]
    public void InvalidGotoAndEnumValues_AreRejected()
    {
        var absolute = Path.GetFullPath("file.cs");
        var badGoto = JsonSerializer.Serialize(new
        {
            protocol = "kodo-launch",
            version = 1,
            requestId = "a",
            filePaths = new[] { absolute },
            goTo = new { filePath = absolute, line = 0, column = 1 },
        });
        var badIntent = """{"protocol":"kodo-launch","version":1,"requestId":"a","windowIntent":"unsupported"}""";

        Assert.Equal("invalid-goto-target", LaunchRequestSerializer.Deserialize(badGoto).ErrorCode);
        Assert.Equal("malformed-json", LaunchRequestSerializer.Deserialize(badIntent).ErrorCode);
    }

    [Fact]
    public void GotoFile_IsAddedToFilePathsDuringDeserialization()
    {
        var absolute = Path.GetFullPath("file.cs");
        var json = JsonSerializer.Serialize(new
        {
            protocol = "kodo-launch",
            version = 1,
            requestId = "a",
            goTo = new { filePath = absolute, line = 4, column = 2 },
        });

        var result = LaunchRequestSerializer.Deserialize(json);

        Assert.True(result.Success);
        Assert.Equal([Path.GetFullPath("file.cs")], result.Request!.FilePaths);
    }
}

public sealed class LaunchRoutingTests
{
    private static readonly string FileA = Path.Combine(Path.GetTempPath(), "kodo-launch-a.txt");
    private static readonly string FileB = Path.Combine(Path.GetTempPath(), "kodo-launch-b.txt");
    private static readonly string FolderA = Path.Combine(Path.GetTempPath(), "kodo-launch-folder-a");
    private static readonly string FolderB = Path.Combine(Path.GetTempPath(), "kodo-launch-folder-b");

    private static LaunchRequest Files(params string[] files) => new() { FilePaths = [.. files] };
    private static LaunchRequest WithIntent(LaunchRequest request, LaunchWindowIntent intent)
    {
        request.WindowIntent = intent;
        return request;
    }
    private static LaunchRequest Folder(string folder) => new() { FolderPaths = [folder] };
    private static WindowOpenSettings Settings(string files = WindowOpenModes.Default, string folders = WindowOpenModes.Default) =>
        new(files, folders);

    [Fact]
    public void NoArguments_FocusesExistingWindow()
    {
        var decision = LaunchRoutingPolicy.Decide(new LaunchRequest(), Settings(), hasExistingWindow: true);

        Assert.Equal(LaunchRouteKind.OpenInExistingWindow, decision.Kind);
    }

    [Fact]
    public void SingleFile_ReusesExistingWindowByDefault()
    {
        var decision = LaunchRoutingPolicy.Decide(Files(FileA), Settings(), hasExistingWindow: true);

        Assert.Equal(LaunchRouteKind.OpenInExistingWindow, decision.Kind);
    }

    [Theory]
    [InlineData(WindowOpenModes.Default, false)]
    [InlineData(WindowOpenModes.Off, false)]
    [InlineData(WindowOpenModes.On, true)]
    public void FileSetting_ControlsDefaultRoute(string mode, bool expectsNewWindow)
    {
        var decision = LaunchRoutingPolicy.Decide(Files(FileA), Settings(files: mode), hasExistingWindow: true);

        Assert.Equal(expectsNewWindow ? LaunchRouteKind.OpenInNewWindow : LaunchRouteKind.OpenInExistingWindow, decision.Kind);
    }

    [Theory]
    [InlineData(WindowOpenModes.Default)]
    [InlineData(WindowOpenModes.Off)]
    public void FolderSetting_ReusesSameOrEmptyWorkspace(string mode)
    {
        var empty = LaunchRoutingPolicy.Decide(Folder(FolderA), Settings(folders: mode), hasExistingWindow: true);
        var same = LaunchRoutingPolicy.Decide(Folder(FolderA), Settings(folders: mode), hasExistingWindow: true, existingFolderPath: FolderA);

        Assert.Equal(LaunchRouteKind.OpenInExistingWindow, empty.Kind);
        Assert.Equal(LaunchRouteKind.OpenInExistingWindow, same.Kind);
    }

    [Fact]
    public void FolderDefault_RequestsNewWindowForDifferentFolder_AndOnAlwaysDoes()
    {
        var different = LaunchRoutingPolicy.Decide(Folder(FolderB), Settings(), hasExistingWindow: true, existingFolderPath: FolderA);
        var on = LaunchRoutingPolicy.Decide(Folder(FolderA), Settings(folders: WindowOpenModes.On), hasExistingWindow: true, existingFolderPath: FolderA);

        Assert.Equal(LaunchRouteKind.OpenInNewWindow, different.Kind);
        Assert.Equal(LaunchRouteKind.OpenInNewWindow, on.Kind);
    }

    [Fact]
    public void ExplicitOverrides_TakePrecedenceOverSettings()
    {
        var reuse = WithIntent(Files(FileA), LaunchWindowIntent.ReuseWindow);
        var newWindow = WithIntent(Files(FileA), LaunchWindowIntent.NewWindow);

        Assert.Equal(LaunchRouteKind.OpenInExistingWindow,
            LaunchRoutingPolicy.Decide(reuse, Settings(files: WindowOpenModes.On), hasExistingWindow: true).Kind);
        Assert.Equal(LaunchRouteKind.OpenInNewWindow,
            LaunchRoutingPolicy.Decide(newWindow, Settings(files: WindowOpenModes.Off), hasExistingWindow: true).Kind);
    }

    [Fact]
    public void MultipleFolders_AreRejected()
    {
        var request = new LaunchRequest { FolderPaths = [FolderA, FolderB] };

        var decision = LaunchRoutingPolicy.Decide(request, Settings(), hasExistingWindow: true);

        Assert.Equal(LaunchRouteKind.Reject, decision.Kind);
        Assert.Equal("multiple-folders-unsupported", decision.ErrorCode);
    }

    [Fact]
    public void WindowModes_NormalizeSupportedValues()
    {
        Assert.Equal(WindowOpenModes.On, WindowOpenModes.Normalize("ON"));
        Assert.Equal(WindowOpenModes.Off, WindowOpenModes.Normalize(" off "));
        Assert.Equal(WindowOpenModes.Default, WindowOpenModes.Normalize(null));
        Assert.Equal(WindowOpenModes.Default, WindowOpenModes.Normalize("invalid"));
    }

    [Fact]
    public void AppSettings_DefaultToDefaultWindowModesAndRoundTrip()
    {
        var settings = new AppSettings();
        Assert.Equal(WindowOpenModes.Default, settings.OpenFilesInNewWindow);
        Assert.Equal(WindowOpenModes.Default, settings.OpenFoldersInNewWindow);

        settings.OpenFilesInNewWindow = WindowOpenModes.On;
        settings.OpenFoldersInNewWindow = WindowOpenModes.Off;
        var reloaded = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;

        Assert.Equal(WindowOpenModes.On, reloaded.OpenFilesInNewWindow);
        Assert.Equal(WindowOpenModes.Off, reloaded.OpenFoldersInNewWindow);
    }

    [Fact]
    public async Task Router_NewWindowRequestFailsInsteadOfReusingExistingWindow()
    {
        var targetCalls = 0;
        var router = new LaunchWindowRouter(
            () => new LaunchWindowTarget
            {
                ApplyAsync = _ => { targetCalls++; return Task.FromResult(LaunchResponse.Ok("x", "reused")); },
            },
            () => Settings());

        var response = await router.RouteAsync(WithIntent(Files(FileA), LaunchWindowIntent.NewWindow));

        Assert.False(response.Success);
        Assert.Equal(LaunchRoutingPolicy.NewWindowUnsupportedCode, response.ErrorCode);
        Assert.Equal(0, targetCalls);
    }

    [Fact]
    public async Task Router_FolderDefaultWithDifferentFolder_FailsInsteadOfReusing()
    {
        var targetCalls = 0;
        var router = new LaunchWindowRouter(
            () => new LaunchWindowTarget
            {
                FolderPathProvider = () => FolderA,
                ApplyAsync = _ => { targetCalls++; return Task.FromResult(LaunchResponse.Ok("x", "reused")); },
            },
            () => Settings());

        var response = await router.RouteAsync(Folder(FolderB));

        Assert.False(response.Success);
        Assert.Equal(LaunchRoutingPolicy.NewWindowUnsupportedCode, response.ErrorCode);
        Assert.Equal(0, targetCalls);
    }

    [Fact]
    public async Task Router_PassesCompleteReuseRequestAndKeepsRequestId()
    {
        LaunchRequest? received = null;
        var request = Files(FileA, FileB);
        request.RequestId = "multi-file";
        var router = new LaunchWindowRouter(
            () => new LaunchWindowTarget
            {
                ApplyAsync = value =>
                {
                    received = value;
                    return Task.FromResult(LaunchResponse.Ok(value.RequestId, "reused"));
                },
            },
            () => Settings());

        var response = await router.RouteAsync(request);

        Assert.True(response.Success);
        Assert.Equal("multi-file", response.RequestId);
        Assert.Equal("reused", response.Route);
        Assert.Equal([FileA, FileB], received!.FilePaths);
    }

    [Fact]
    public async Task Router_ReportsTargetFailure()
    {
        var router = new LaunchWindowRouter(
            () => new LaunchWindowTarget
            {
                ApplyAsync = value => Task.FromResult(LaunchResponse.Fail(value.RequestId, "path-not-found", "missing")),
            },
            () => Settings());
        var request = Files(FileA);
        request.RequestId = "missing";

        var response = await router.RouteAsync(request);

        Assert.False(response.Success);
        Assert.Equal("path-not-found", response.ErrorCode);
        Assert.Equal("missing", response.RequestId);
    }

    [Fact]
    public async Task Router_SerializesConcurrentRequests()
    {
        var probe = new RouterProbe();
        var router = new LaunchWindowRouter(
            () => new LaunchWindowTarget { ApplyAsync = probe.ApplyAsync },
            () => Settings());
        var requests = Enumerable.Range(0, 8)
            .Select(index => new LaunchRequest { RequestId = $"request-{index}", FilePaths = [FileA] })
            .ToList();

        var responses = await Task.WhenAll(requests.Select(router.RouteAsync));

        Assert.All(responses, response => Assert.True(response.Success));
        Assert.Equal(1, probe.MaxActive);
        Assert.Equal(requests.Select(request => request.RequestId).OrderBy(id => id),
            responses.Select(response => response.RequestId).OrderBy(id => id));
    }

    private sealed class RouterProbe
    {
        private int _active;
        private int _maxActive;
        private readonly object _lock = new();

        public int MaxActive => _maxActive;

        public async Task<LaunchResponse> ApplyAsync(LaunchRequest request)
        {
            var active = Interlocked.Increment(ref _active);
            lock (_lock)
            {
                if (active > _maxActive) _maxActive = active;
            }
            await Task.Delay(25);
            Interlocked.Decrement(ref _active);
            return LaunchResponse.Ok(request.RequestId, "reused");
        }
    }
}

public sealed class SingleInstanceIpcTests
{
    private static string NewPipeName() => "Kodo_Test_Pipe_" + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task ServerAndClient_RoundTripStructuredRequest()
    {
        var pipeName = NewPipeName();
        using var server = new SingleInstanceIpcServer(pipeName, request =>
            Task.FromResult(LaunchResponse.Ok(request.RequestId, "reused", request.FilePaths.Count.ToString())));
        server.Start();
        var request = new LaunchRequest { RequestId = "ipc-1", FilePaths = [Path.GetFullPath("a.txt"), Path.GetFullPath("b.txt")] };

        var response = await SingleInstanceIpcClient.SendAsync(pipeName, request, TimeSpan.FromSeconds(5));

        Assert.True(response.Success);
        Assert.Equal("ipc-1", response.RequestId);
        Assert.Equal("reused", response.Route);
        Assert.Equal("2", response.Message);
    }

    [Fact]
    public async Task ClientWithoutServer_ReturnsObservableTransportFailure()
    {
        var pipeName = NewPipeName();
        var request = new LaunchRequest { RequestId = "no-server" };

        var response = await SingleInstanceIpcClient.SendAsync(pipeName, request, TimeSpan.FromMilliseconds(250));

        Assert.False(response.Success);
        Assert.Equal("no-server", response.RequestId);
        Assert.True(LaunchResponse.IsTransportFailureCode(response.ErrorCode));
    }

    [Fact]
    public async Task MalformedAndEmptyFrames_ReturnFailuresAndServerContinues()
    {
        var pipeName = NewPipeName();
        using var server = new SingleInstanceIpcServer(pipeName, request =>
            Task.FromResult(LaunchResponse.Ok(request.RequestId, "reused")));
        server.Start();

        var malformedResponse = await SendRawAsync(pipeName, "{bad");
        var emptyResponse = await SendRawAsync(pipeName, "");
        var valid = await SingleInstanceIpcClient.SendAsync(pipeName, new LaunchRequest { RequestId = "valid" }, TimeSpan.FromSeconds(5));

        Assert.False(malformedResponse.Success);
        Assert.Equal("malformed-json", malformedResponse.ErrorCode);
        Assert.False(emptyResponse.Success);
        Assert.Equal("empty-request", emptyResponse.ErrorCode);
        Assert.True(valid.Success);
        Assert.Equal("valid", valid.RequestId);
    }

    [Fact]
    public async Task ConcurrentClients_AllReceiveMatchingResponses()
    {
        var pipeName = NewPipeName();
        using var server = new SingleInstanceIpcServer(pipeName, async request =>
        {
            await Task.Delay(20);
            return LaunchResponse.Ok(request.RequestId, "reused");
        });
        server.Start();
        var requests = Enumerable.Range(0, 8)
            .Select(index => new LaunchRequest { RequestId = $"ipc-{index}" })
            .ToList();

        var responses = await Task.WhenAll(requests.Select(request =>
            SingleInstanceIpcClient.SendAsync(pipeName, request, TimeSpan.FromSeconds(8))));

        Assert.All(responses, response => Assert.True(response.Success));
        Assert.Equal(
            requests.Select(request => request.RequestId).OrderBy(id => id),
            responses.Select(response => response.RequestId).OrderBy(id => id));
    }

    [Fact]
    public async Task DisposedServer_RejectsFurtherHandoffs()
    {
        var pipeName = NewPipeName();
        var server = new SingleInstanceIpcServer(pipeName, request =>
            Task.FromResult(LaunchResponse.Ok(request.RequestId, "reused")));
        server.Start();
        var first = await SingleInstanceIpcClient.SendAsync(pipeName, new LaunchRequest { RequestId = "first" }, TimeSpan.FromSeconds(5));
        Assert.True(first.Success);

        server.Dispose();
        var second = await SingleInstanceIpcClient.SendAsync(pipeName, new LaunchRequest { RequestId = "second" }, TimeSpan.FromMilliseconds(250));

        Assert.False(second.Success);
        Assert.True(LaunchResponse.IsTransportFailureCode(second.ErrorCode));
        if (!OperatingSystem.IsWindows())
        {
            var socketPath = Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + pipeName);
            Assert.False(File.Exists(socketPath));
        }
    }

    [Fact]
    public async Task HandlerException_BecomesStructuredFailure()
    {
        var pipeName = NewPipeName();
        using var server = new SingleInstanceIpcServer(pipeName, _ => throw new InvalidOperationException("boom"));
        server.Start();

        var response = await SingleInstanceIpcClient.SendAsync(pipeName, new LaunchRequest { RequestId = "boom" }, TimeSpan.FromSeconds(5));

        Assert.False(response.Success);
        Assert.Equal("handler-error", response.ErrorCode);
        Assert.Equal("boom", response.RequestId);
    }

    private static async Task<LaunchResponse> SendRawAsync(string pipeName, string payload)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                await client.ConnectAsync(250, CancellationToken.None);
                break;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                if (DateTime.UtcNow >= deadline) throw;
            }
        }

        await SingleInstanceIpc.WriteFrameAsync(client, payload, CancellationToken.None);
        var responsePayload = await SingleInstanceIpc.ReadFrameAsync(client, CancellationToken.None);
        return LaunchResponse.Deserialize(responsePayload, string.Empty);
    }
}

public sealed class SingleInstanceLockTests
{
    private static string NewMutexName() => "Kodo_Test_Mutex_" + Guid.NewGuid().ToString("N");

    [Fact]
    public void SecondOwner_IsBlockedUntilFirstOwnerReleases()
    {
        var name = NewMutexName();
        var first = SingleInstanceLock.TryAcquire(name, TimeSpan.Zero);
        Assert.NotNull(first);

        SingleInstanceLock? second = null;
        var thread = new Thread(() => { second = SingleInstanceLock.TryAcquire(name, TimeSpan.Zero); });
        thread.Start();
        thread.Join();

        Assert.Null(second);
        first!.Dispose();

        var reacquired = SingleInstanceLock.TryAcquire(name, TimeSpan.Zero);
        Assert.NotNull(reacquired);
        reacquired!.Dispose();
    }

    [Fact]
    public void TryAcquire_WaitsForHolderToExit()
    {
        var name = NewMutexName();
        var acquired = new ManualResetEventSlim(false);
        var holder = new Thread(() =>
        {
            using var held = SingleInstanceLock.TryAcquire(name, TimeSpan.Zero);
            acquired.Set();
            Thread.Sleep(200);
        });
        holder.Start();
        Assert.True(acquired.Wait(TimeSpan.FromSeconds(2)));

        var reacquired = SingleInstanceLock.TryAcquire(name, TimeSpan.FromSeconds(3));
        holder.Join();

        Assert.NotNull(reacquired);
        reacquired!.Dispose();
    }

    [Fact]
    public void AbandonedOwner_CanBeRecovered()
    {
        var name = NewMutexName();
        var holder = new Thread(() =>
        {
            var held = SingleInstanceLock.TryAcquire(name, TimeSpan.Zero);
            Assert.NotNull(held);
        });
        holder.Start();
        holder.Join();

        var recovered = SingleInstanceLock.TryAcquire(name, TimeSpan.FromSeconds(1));

        Assert.NotNull(recovered);
        recovered!.Dispose();
    }
}
