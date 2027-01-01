// Licensed under the GNU GPL-v3.0
using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Kodo.Tests;

public sealed class LaunchRequestDedupTests
{
    private static string NewPipeName() => "Kodo_Test_Dedup_Pipe_" + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task RetriedRequestAfterLostResponse_ReusesCachedResponse()
    {
        var pipeName = NewPipeName();
        var handlerInvocations = 0;
        var handlerInvoked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new SingleInstanceIpcServer(pipeName, request =>
        {
            Interlocked.Increment(ref handlerInvocations);
            handlerInvoked.TrySetResult(true);
            return Task.FromResult(LaunchResponse.Ok(request.RequestId, "reused", "cached"));
        });
        server.Start();
        var payload = LaunchRequestSerializer.Serialize(new LaunchRequest
        {
            RequestId = "retry-dropped-response",
            FilePaths = [Path.GetFullPath("retry.txt")],
        });

        var firstClient = await ConnectRawAsync(pipeName);
        await SingleInstanceIpc.WriteFrameAsync(firstClient, payload, CancellationToken.None);
        await handlerInvoked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        firstClient.Dispose();

        var response = await SendRawAsync(pipeName, payload);

        Assert.True(response.Success);
        Assert.Equal("retry-dropped-response", response.RequestId);
        Assert.Equal("reused", response.Route);
        Assert.Equal("cached", response.Message);
        Assert.Equal(1, Volatile.Read(ref handlerInvocations));
    }

    [Fact]
    public async Task ConcurrentDuplicateRequests_InvokeHandlerOnceAndBothSucceed()
    {
        var pipeName = NewPipeName();
        var handlerInvocations = 0;
        var handlerEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHandler = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new SingleInstanceIpcServer(pipeName, async request =>
        {
            Interlocked.Increment(ref handlerInvocations);
            handlerEntered.TrySetResult(true);
            await releaseHandler.Task.ConfigureAwait(false);
            return LaunchResponse.Ok(request.RequestId, "reused", "once");
        });
        server.Start();
        var payload = LaunchRequestSerializer.Serialize(new LaunchRequest
        {
            RequestId = "concurrent-duplicate",
            FilePaths = [Path.GetFullPath("concurrent.txt")],
        });

        var firstTask = SendRawAsync(pipeName, payload);
        await handlerEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var secondTask = SendRawAsync(pipeName, payload);
        await Task.Delay(100);
        releaseHandler.TrySetResult(true);

        var responses = await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(responses, response =>
        {
            Assert.True(response.Success);
            Assert.Equal("concurrent-duplicate", response.RequestId);
            Assert.Equal("once", response.Message);
        });
        Assert.Equal(1, Volatile.Read(ref handlerInvocations));
    }

    [Fact]
    public async Task SameRequestIdWithDifferentPayload_ReturnsConflictWithoutInvokingHandler()
    {
        var pipeName = NewPipeName();
        var handlerInvocations = 0;
        using var server = new SingleInstanceIpcServer(pipeName, request =>
        {
            Interlocked.Increment(ref handlerInvocations);
            return Task.FromResult(LaunchResponse.Ok(request.RequestId, "reused"));
        });
        server.Start();
        var firstPayload = LaunchRequestSerializer.Serialize(new LaunchRequest
        {
            RequestId = "duplicate-id",
            FilePaths = [Path.GetFullPath("first.txt")],
        });
        var secondPayload = LaunchRequestSerializer.Serialize(new LaunchRequest
        {
            RequestId = "duplicate-id",
            FilePaths = [Path.GetFullPath("second.txt")],
        });

        var first = await SendRawAsync(pipeName, firstPayload);
        var second = await SendRawAsync(pipeName, secondPayload);

        Assert.True(first.Success);
        Assert.False(second.Success);
        Assert.Equal("request-id-conflict", second.ErrorCode);
        Assert.Equal("duplicate-id", second.RequestId);
        Assert.Equal(1, Volatile.Read(ref handlerInvocations));
    }

    [Fact]
    public async Task MalformedRequests_AreNotCachedAndStillReturnFailure()
    {
        var pipeName = NewPipeName();
        var handlerInvocations = 0;
        using var server = new SingleInstanceIpcServer(pipeName, request =>
        {
            Interlocked.Increment(ref handlerInvocations);
            return Task.FromResult(LaunchResponse.Ok(request.RequestId, "reused"));
        });
        server.Start();

        var first = await SendRawAsync(pipeName, "{bad");
        var second = await SendRawAsync(pipeName, "{bad");

        Assert.False(first.Success);
        Assert.Equal("malformed-json", first.ErrorCode);
        Assert.False(second.Success);
        Assert.Equal("malformed-json", second.ErrorCode);
        Assert.Equal(0, Volatile.Read(ref handlerInvocations));
    }

    [Fact]
    public async Task ExpiredDedupeEntry_AllowsHandlerToRunAgain()
    {
        var pipeName = NewPipeName();
        var handlerInvocations = 0;
        using var server = new SingleInstanceIpcServer(
            pipeName,
            request =>
            {
                Interlocked.Increment(ref handlerInvocations);
                var count = Volatile.Read(ref handlerInvocations);
                return Task.FromResult(LaunchResponse.Ok(request.RequestId, "reused", count.ToString()));
            },
            TimeSpan.FromMilliseconds(150));
        server.Start();
        var payload = LaunchRequestSerializer.Serialize(new LaunchRequest
        {
            RequestId = "expiring-id",
            FilePaths = [Path.GetFullPath("expire.txt")],
        });

        var first = await SendRawAsync(pipeName, payload);
        await Task.Delay(300);
        var second = await SendRawAsync(pipeName, payload);

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal("1", first.Message);
        Assert.Equal("2", second.Message);
        Assert.Equal(2, Volatile.Read(ref handlerInvocations));
    }

    private static async Task<LaunchResponse> SendRawAsync(string pipeName, string payload)
    {
        using var client = await ConnectRawAsync(pipeName);
        await SingleInstanceIpc.WriteFrameAsync(client, payload, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var responsePayload = await SingleInstanceIpc.ReadFrameAsync(client, timeout.Token);
        return LaunchResponse.Deserialize(responsePayload, string.Empty);
    }

    private static async Task<NamedPipeClientStream> ConnectRawAsync(string pipeName)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await client.ConnectAsync(250, CancellationToken.None);
                return client;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                client.Dispose();
                if (DateTime.UtcNow >= deadline) throw;
                await Task.Delay(50);
            }
        }
    }
}
