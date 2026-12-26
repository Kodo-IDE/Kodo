// Licensed under the GNU GPL-v3.0
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo;

internal static class SingleInstanceIpc
{
    public const int MaximumPayloadBytes = 1024 * 1024;

    public static async Task<string?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        var headerRead = await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (headerRead == 0) return null;
        if (headerRead != header.Length) throw new InvalidDataException("The IPC frame header is incomplete.");

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 0 || length > MaximumPayloadBytes)
            throw new InvalidDataException("The IPC frame length is invalid.");
        if (length == 0) return string.Empty;

        var payload = new byte[length];
        var payloadRead = await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        if (payloadRead != length) throw new InvalidDataException("The IPC frame payload is incomplete.");
        return Encoding.UTF8.GetString(payload);
    }

    public static async Task WriteFrameAsync(Stream stream, string payload, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(payload ?? string.Empty);
        if (bytes.Length > MaximumPayloadBytes)
            throw new InvalidDataException("The IPC frame payload is too large.");

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
        }
        return total;
    }
}

internal sealed class SingleInstanceIpcServer : IDisposable
{
    private const int MaximumDedupeEntries = 256;
    private readonly string _pipeName;
    private readonly Func<LaunchRequest, Task<LaunchResponse>> _handler;
    private readonly TimeSpan _dedupeWindow;
    private readonly object _dedupeLock = new();
    private readonly Dictionary<string, DedupeEntry> _dedupe = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cancellation = new();
    private Task? _acceptLoop;

    public SingleInstanceIpcServer(
        string pipeName,
        Func<LaunchRequest, Task<LaunchResponse>> handler,
        TimeSpan? dedupeWindow = null)
    {
        _pipeName = pipeName;
        _handler = handler;
        _dedupeWindow = dedupeWindow ?? TimeSpan.FromMinutes(2);
        if (_dedupeWindow < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(dedupeWindow));
    }

    private sealed class DedupeEntry
    {
        public DedupeEntry(string payload, DateTime expiresUtc, Task<LaunchResponse> response)
        {
            Payload = payload;
            ExpiresUtc = expiresUtc;
            Response = response;
        }

        public string Payload { get; }
        public DateTime ExpiresUtc { get; }
        public Task<LaunchResponse> Response { get; }
    }

    public void Start()
    {
        RemoveStaleUnixSocket();
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public void Dispose()
    {
        try { _cancellation.Cancel(); } catch { }
        try { _acceptLoop?.Wait(TimeSpan.FromSeconds(2)); } catch { }
        ClearDedupe();
        _cancellation.Dispose();
        DeleteUnixSocket();
    }

    private async Task AcceptLoopAsync()
    {
        var token = _cancellation.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 16,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                var connected = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connected, token), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug($"Single-instance pipe listener for '{_pipeName}' failed; retrying in 250ms.", ex);
                try { await Task.Delay(250, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream stream, CancellationToken shutdownToken)
    {
        using (stream)
        {
            string? requestId = string.Empty;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var payload = await SingleInstanceIpc.ReadFrameAsync(stream, timeout.Token).ConfigureAwait(false);
                if (payload is null) return;

                var parse = LaunchRequestSerializer.Deserialize(payload);
                LaunchResponse response;
                if (!parse.Success)
                {
                    response = LaunchResponse.Fail(string.Empty, parse.ErrorCode ?? "invalid-request", parse.ErrorMessage ?? "The launch request is invalid.");
                }
                else
                {
                    var request = parse.Request!;
                    requestId = request.RequestId;
                    response = await GetOrInvokeHandlerAsync(request, payload).ConfigureAwait(false);
                }

                var serialized = System.Text.Json.JsonSerializer.Serialize(response, LaunchRequestJson.Options);
                await SingleInstanceIpc.WriteFrameAsync(stream, serialized, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                KodoDiagnostics.LogDebug($"Single-instance client handling timed out for request '{requestId}'.");
            }
            catch (Exception ex)
            {
                KodoDiagnostics.LogDebug($"Single-instance client handling failed for request '{requestId}'.", ex);
            }
        }
    }

    private async Task<LaunchResponse> GetOrInvokeHandlerAsync(LaunchRequest request, string payload)
    {
        Task<LaunchResponse>? existingTask;
        TaskCompletionSource<LaunchResponse>? ownerSource = null;
        lock (_dedupeLock)
        {
            PruneExpiredLocked(DateTime.UtcNow);
            if (_dedupe.TryGetValue(request.RequestId, out var existing))
            {
                if (!string.Equals(existing.Payload, payload, StringComparison.Ordinal))
                    return LaunchResponse.Fail(request.RequestId, "request-id-conflict", "The launch request id was already used with different request data.");
                existingTask = existing.Response;
            }
            else
            {
                ownerSource = new TaskCompletionSource<LaunchResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                _dedupe[request.RequestId] = new DedupeEntry(payload, DateTime.UtcNow + _dedupeWindow, ownerSource.Task);
                TrimToCapacityLocked();
                existingTask = null;
            }
        }

        if (existingTask is not null)
            return await existingTask.ConfigureAwait(false);

        LaunchResponse response;
        try
        {
            response = await _handler(request).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(response.RequestId))
                response.RequestId = request.RequestId;
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogWarning("Single-instance launch handler failed.", ex);
            response = LaunchResponse.Fail(request.RequestId, "handler-error", ex.Message);
        }

        ownerSource!.TrySetResult(response);
        return response;
    }

    private void PruneExpiredLocked(DateTime now)
    {
        if (_dedupe.Count == 0) return;
        List<string>? expired = null;
        foreach (var pair in _dedupe)
        {
            if (pair.Value.ExpiresUtc <= now)
                (expired ??= []).Add(pair.Key);
        }
        if (expired is null) return;
        foreach (var key in expired)
            _dedupe.Remove(key);
    }

    private void TrimToCapacityLocked()
    {
        while (_dedupe.Count > MaximumDedupeEntries)
        {
            string? oldestKey = null;
            var oldestExpiry = DateTime.MaxValue;
            foreach (var pair in _dedupe)
            {
                if (pair.Value.ExpiresUtc < oldestExpiry)
                {
                    oldestExpiry = pair.Value.ExpiresUtc;
                    oldestKey = pair.Key;
                }
            }
            if (oldestKey is null) return;
            _dedupe.Remove(oldestKey);
        }
    }

    private void ClearDedupe()
    {
        lock (_dedupeLock)
        {
            _dedupe.Clear();
        }
    }

    private string? UnixSocketPath()
    {
        if (OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(_pipeName)) return null;
        return Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + _pipeName);
    }

    private void RemoveStaleUnixSocket()
    {
        var socketPath = UnixSocketPath();
        if (socketPath is null) return;
        try
        {
            if (!File.Exists(socketPath)) return;
            File.Delete(socketPath);
            KodoDiagnostics.LogDebug($"Removed stale single-instance pipe socket '{socketPath}'.");
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Could not remove stale single-instance pipe socket.", ex);
        }
    }

    private void DeleteUnixSocket()
    {
        var socketPath = UnixSocketPath();
        if (socketPath is null) return;
        try
        {
            if (File.Exists(socketPath)) File.Delete(socketPath);
        }
        catch (Exception ex)
        {
            KodoDiagnostics.LogDebug("Could not delete single-instance pipe socket.", ex);
        }
    }
}

internal static class SingleInstanceIpcClient
{
    public static async Task<LaunchResponse> SendAsync(
        string pipeName, LaunchRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var payload = LaunchRequestSerializer.Serialize(request);
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastError = null;

        while (!cancellationToken.IsCancellationRequested && DateTime.UtcNow < deadline)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) break;
            var connectTimeout = (int)Math.Clamp(Math.Min(500, remaining.TotalMilliseconds), 50, 500);
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attempt.CancelAfter(remaining);
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(connectTimeout, attempt.Token).ConfigureAwait(false);
                await SingleInstanceIpc.WriteFrameAsync(client, payload, attempt.Token).ConfigureAwait(false);
                var responsePayload = await SingleInstanceIpc.ReadFrameAsync(client, attempt.Token).ConfigureAwait(false);
                if (responsePayload is null)
                {
                    lastError = new IOException("The primary instance closed the connection without a response.");
                }
                else
                {
                    var response = LaunchResponse.Deserialize(responsePayload, request.RequestId);
                    if (string.Equals(response.ErrorCode, "invalid-response", StringComparison.Ordinal))
                    {
                        lastError = new InvalidDataException(response.Message);
                    }
                    else
                    {
                        return response;
                    }
                }
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException)
            {
                lastError = ex;
            }

            var delay = TimeSpan.FromMilliseconds(150);
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) break;
            try { await Task.Delay(left < delay ? left : delay, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }

        if (cancellationToken.IsCancellationRequested)
            return LaunchResponse.Fail(request.RequestId, "handoff-failed", RegionalSpelling.Apply("The launch handoff was canceled."));

        var message = lastError is null
            ? "The primary Kodo instance did not accept the launch request before the timeout."
            : $"The primary Kodo instance did not accept the launch request: {lastError.Message}";
        return LaunchResponse.Fail(request.RequestId, "handoff-timeout", message);
    }
}

internal sealed class SingleInstanceLock : IDisposable
{
    private readonly Mutex _mutex;
    private bool _disposed;

    private SingleInstanceLock(Mutex mutex) => _mutex = mutex;

    public static SingleInstanceLock? TryAcquire(string mutexName, TimeSpan waitTimeout, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + waitTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mutex = new Mutex(false, mutexName);
            try
            {
                if (mutex.WaitOne(0)) return new SingleInstanceLock(mutex);
            }
            catch (AbandonedMutexException)
            {
                return new SingleInstanceLock(mutex);
            }
            catch
            {
                mutex.Dispose();
                throw;
            }

            mutex.Dispose();
            if (DateTime.UtcNow >= deadline) return null;
            Thread.Sleep(50);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _mutex.ReleaseMutex(); } catch { }
        _mutex.Dispose();
    }
}
