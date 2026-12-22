// Licensed under the GNU GPL-v3.0
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Kodo;

public partial class MainWindow
{
    private readonly object _appLoadingLock = new();
    private readonly Dictionary<long, (string Label, double? Progress)> _appLoadingOperations = new();
    private readonly DispatcherTimer _appLoadingRevealTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private long _nextAppLoadingOperationId;
    private bool _appLoadingTimerHooked;
    private bool _isAppLoadingVisible;
    private string _appLoadingLabel = string.Empty;
    private double _appLoadingProgress;
    private string _appLoadingPercentText = "0%";

    public bool IsAppLoadingVisible => _isAppLoadingVisible;
    public string AppLoadingLabel => _appLoadingLabel;
    public double AppLoadingProgress => _appLoadingProgress;
    public string AppLoadingPercentText => _appLoadingPercentText;

    internal static string FormatProgressPercent(double percent) =>
        $"{Math.Clamp((int)Math.Floor(percent), 0, 100)}%";

    private AppLoadingOperation BeginAppLoading(string label)
    {
        long id;
        lock (_appLoadingLock)
        {
            id = ++_nextAppLoadingOperationId;
            _appLoadingOperations[id] = (label, null);
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            if (!_appLoadingRevealTimer.IsEnabled)
            {
                if (!_appLoadingTimerHooked)
                {
                    _appLoadingRevealTimer.Tick += AppLoadingRevealTimer_OnTick;
                    _appLoadingTimerHooked = true;
                }
                _appLoadingRevealTimer.Start();
            }
            UpdateAppLoadingState();
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_appLoadingRevealTimer.IsEnabled)
                {
                    if (!_appLoadingTimerHooked)
                    {
                        _appLoadingRevealTimer.Tick += AppLoadingRevealTimer_OnTick;
                        _appLoadingTimerHooked = true;
                    }
                    _appLoadingRevealTimer.Start();
                }
                UpdateAppLoadingState();
            });
        }

        return new AppLoadingOperation(this, id);
    }

    private void AppLoadingRevealTimer_OnTick(object? sender, EventArgs e)
    {
        _appLoadingRevealTimer.Stop();
        lock (_appLoadingLock)
        {
            if (_appLoadingOperations.Count == 0)
                return;
        }
        _isAppLoadingVisible = true;
        OnPropertyChanged(nameof(IsAppLoadingVisible));
        UpdateAppLoadingState();
    }

    private void UpdateAppLoadingOperation(long id, string? label, double? progress)
    {
        lock (_appLoadingLock)
        {
            if (!_appLoadingOperations.TryGetValue(id, out var operation))
                return;
            _appLoadingOperations[id] = (label ?? operation.Label,
                progress.HasValue ? Math.Clamp(progress.Value, 0, 1) : operation.Progress);
        }
        DispatchAppLoadingStateUpdate();
    }

    private void EndAppLoadingOperation(long id)
    {
        bool hasOperations;
        lock (_appLoadingLock)
        {
            _appLoadingOperations.Remove(id);
            hasOperations = _appLoadingOperations.Count > 0;
        }

        if (!hasOperations)
        {
            if (Dispatcher.UIThread.CheckAccess())
                HideAppLoadingIndicator();
            else
                Dispatcher.UIThread.Post(HideAppLoadingIndicator);
        }
        else
        {
            DispatchAppLoadingStateUpdate();
        }
    }

    private void DispatchAppLoadingStateUpdate()
    {
        if (Dispatcher.UIThread.CheckAccess())
            UpdateAppLoadingState();
        else
            Dispatcher.UIThread.Post(UpdateAppLoadingState);
    }

    private void UpdateAppLoadingState()
    {
        string label;
        double? progress;
        lock (_appLoadingLock)
        {
            var count = _appLoadingOperations.Count;
            if (count == 0)
                return;
            var latest = _appLoadingOperations.MaxBy(operation => operation.Key).Value;
            label = count > 1 ? $"{latest.Label} ({count} tasks)" : latest.Label;
            progress = latest.Progress;
            if (!progress.HasValue)
            {
                var known = _appLoadingOperations.Values
                    .Where(operation => operation.Progress.HasValue)
                    .Select(operation => operation.Progress!.Value)
                    .ToList();
                if (known.Count > 0) progress = known.Average();
            }
        }

        var value = progress ?? 0;
        var percentText = FormatProgressPercent(value * 100);
        if (_appLoadingLabel != label)
        {
            _appLoadingLabel = label;
            OnPropertyChanged(nameof(AppLoadingLabel));
        }
        if (Math.Abs(_appLoadingProgress - value) > 0.001)
        {
            _appLoadingProgress = value;
            OnPropertyChanged(nameof(AppLoadingProgress));
        }
        if (!string.Equals(_appLoadingPercentText, percentText, StringComparison.Ordinal))
        {
            _appLoadingPercentText = percentText;
            OnPropertyChanged(nameof(AppLoadingPercentText));
        }
    }

    private void HideAppLoadingIndicator()
    {
        _appLoadingRevealTimer.Stop();
        if (!_isAppLoadingVisible)
            return;
        _isAppLoadingVisible = false;
        OnPropertyChanged(nameof(IsAppLoadingVisible));
    }

    private sealed class AppLoadingOperation(MainWindow owner, long id) : IDisposable
    {
        private MainWindow? _owner = owner;

        public void Report(double? progress = null, string? label = null)
            => _owner?.UpdateAppLoadingOperation(id, label, progress);

        public void Dispose()
            => System.Threading.Interlocked.Exchange(ref _owner, null)?.EndAppLoadingOperation(id);
    }
}
