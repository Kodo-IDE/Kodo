// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Kodo.Tests;

public sealed class LaunchRouterAffinityTests
{
    [Fact]
    public async Task RouteAsync_UnderContention_RunsWindowOperationsOnCapturedUiThread()
    {
        using var ui = new SingleThreadUiContext();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var violations = new List<string>();
        var violationsLock = new object();
        var active = 0;
        var maxActive = 0;
        var activeLock = new object();

        void VerifyUi(string operation)
        {
            if (Environment.CurrentManagedThreadId != ui.ThreadId)
            {
                lock (violationsLock) violations.Add($"{operation} ran on thread {Environment.CurrentManagedThreadId}, expected {ui.ThreadId}");
            }
            else if (!ReferenceEquals(SynchronizationContext.Current, ui))
            {
                lock (violationsLock) violations.Add($"{operation} ran without the UI synchronization context");
            }
        }

        var router = new LaunchWindowRouter(
            () =>
            {
                VerifyUi("TargetProvider");
                return new LaunchWindowTarget
                {
                    FolderPathProvider = () =>
                    {
                        VerifyUi("FolderPathProvider");
                        return null;
                    },
                    ApplyAsync = async request =>
                    {
                        VerifyUi("ApplyAsync start");
                        var current = Interlocked.Increment(ref active);
                        lock (activeLock)
                        {
                            if (current > maxActive) maxActive = current;
                        }

                        if (request.RequestId == "first")
                        {
                            firstStarted.TrySetResult();
                            await releaseFirst.Task;
                        }

                        VerifyUi("ApplyAsync end");
                        Interlocked.Decrement(ref active);
                        return LaunchResponse.Ok(request.RequestId, "reused");
                    },
                };
            },
            () =>
            {
                VerifyUi("SettingsProvider");
                return new WindowOpenSettings(WindowOpenModes.Default, WindowOpenModes.Default);
            });

        var firstTask = ui.RunAsync(() => router.RouteAsync(new LaunchRequest
        {
            RequestId = "first",
            FilePaths = [Path.GetFullPath("first.txt")],
        }));
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondTask = ui.RunAsync(() =>
        {
            var pending = router.RouteAsync(new LaunchRequest
            {
                RequestId = "second",
                FilePaths = [Path.GetFullPath("second.txt")],
            });
            secondQueued.TrySetResult();
            return pending;
        });
        await secondQueued.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(secondTask.IsCompleted);

        releaseFirst.TrySetResult();
        var responses = await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(5));

        lock (violationsLock)
            Assert.Empty(violations);
        Assert.Equal(1, maxActive);
        Assert.Equal("first", responses[0].RequestId);
        Assert.Equal("second", responses[1].RequestId);
        Assert.All(responses, response => Assert.True(response.Success));
    }

    private sealed class SingleThreadUiContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly ManualResetEventSlim _ready = new();
        private readonly Thread _thread;

        public SingleThreadUiContext()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "Launch router test UI thread" };
            _thread.Start();
            _ready.Wait();
        }

        public int ThreadId { get; private set; }

        public override void Post(SendOrPostCallback d, object? state)
        {
            try { _queue.Add((d, state)); }
            catch (InvalidOperationException) { }
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (Environment.CurrentManagedThreadId == ThreadId)
            {
                d(state);
                return;
            }

            using var completed = new ManualResetEventSlim();
            Exception? error = null;
            Post(_ =>
            {
                try { d(state); }
                catch (Exception ex) { error = ex; }
                finally { completed.Set(); }
            }, null);
            completed.Wait();
            if (error is not null) throw error;
        }

        public Task<T> RunAsync<T>(Func<Task<T>> action)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(_ => _ = ExecuteAsync(action, completion), null);
            return completion.Task;
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _ready.Dispose();
            _queue.Dispose();
        }

        private async Task ExecuteAsync<T>(Func<Task<T>> action, TaskCompletionSource<T> completion)
        {
            try
            {
                completion.TrySetResult(await action());
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }

        private void Run()
        {
            ThreadId = Environment.CurrentManagedThreadId;
            SynchronizationContext.SetSynchronizationContext(this);
            _ready.Set();
            foreach (var item in _queue.GetConsumingEnumerable())
                item.Callback(item.State);
        }
    }
}
