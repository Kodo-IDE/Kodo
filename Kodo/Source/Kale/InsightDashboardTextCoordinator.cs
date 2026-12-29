// Licensed under the GNU GPL-v3.0
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Kodo.Kale;

public sealed class InsightDashboardTextCoordinator
{
    private readonly object _gate = new();
    private readonly Dictionary<InsightExplanationSection, int> _versions = new();
    private readonly Dictionary<InsightExplanationSection, CancellationTokenSource> _cancellations = new();
    private readonly Dictionary<InsightExplanationSection, string> _cachedKeys = new();
    private readonly Dictionary<InsightExplanationSection, string> _cachedText = new();
    private readonly Dictionary<InsightExplanationSection, string> _activeKeys = new();

    public string GetOrFallback(IKaleInsightExplanationContext context)
    {
        lock (_gate)
        {
            if (context.CanGenerate &&
                _cachedKeys.TryGetValue(context.Section, out var key) &&
                string.Equals(key, context.CacheKey, StringComparison.Ordinal) &&
                _cachedText.TryGetValue(context.Section, out var cached) &&
                !string.IsNullOrWhiteSpace(cached))
                return cached;
            return context.Fallback;
        }
    }

    public bool TryGetCached(InsightExplanationSection section, string cacheKey, out string text)
    {
        lock (_gate)
        {
            text = string.Empty;
            if (!_cachedKeys.TryGetValue(section, out var key) || !string.Equals(key, cacheKey, StringComparison.Ordinal)) return false;
            if (!_cachedText.TryGetValue(section, out var cached) || string.IsNullOrWhiteSpace(cached)) return false;
            text = cached;
            return true;
        }
    }

    public void Request(
        IKaleInsightExplanationContext context,
        Func<IKaleInsightExplanationContext, CancellationToken, string?> generator,
        Action<string>? onReady = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(generator);
        CancellationTokenSource? previous;
        CancellationTokenSource? current;
        int version;
        lock (_gate)
        {
            _cancellations.TryGetValue(context.Section, out previous);
            if (context.CanGenerate &&
                previous is not null &&
                _activeKeys.TryGetValue(context.Section, out var activeKey) &&
                string.Equals(activeKey, context.CacheKey, StringComparison.Ordinal))
                return;
            _cancellations.Remove(context.Section);
            version = _versions.TryGetValue(context.Section, out var existing) ? existing + 1 : 1;
            _versions[context.Section] = version;
            if (!context.CanGenerate)
            {
                _cachedKeys.Remove(context.Section);
                _cachedText.Remove(context.Section);
                _activeKeys.Remove(context.Section);
                current = null;
            }
            else
            {
                if (_cachedKeys.TryGetValue(context.Section, out var cachedKey) &&
                    string.Equals(cachedKey, context.CacheKey, StringComparison.Ordinal))
                {
                    _activeKeys.Remove(context.Section);
                    previous?.Cancel();
                    previous?.Dispose();
                    return;
                }
                current = new CancellationTokenSource();
                _cancellations[context.Section] = current;
                _activeKeys[context.Section] = context.CacheKey;
            }
        }
        previous?.Cancel();
        previous?.Dispose();
        if (current is null)
        {
            onReady?.Invoke(context.Fallback);
            return;
        }
        var token = current.Token;
        _ = Task.Run(() =>
        {
            string? generated = null;
            try
            {
                token.ThrowIfCancellationRequested();
                generated = generator(context, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                generated = null;
            }
            var finalText = string.IsNullOrWhiteSpace(generated) ? context.Fallback : generated!;
            var shouldNotify = false;
            lock (_gate)
            {
                if (!_versions.TryGetValue(context.Section, out var latest) || latest != version)
                    return;
                if (!_cancellations.TryGetValue(context.Section, out var active) || !ReferenceEquals(active, current))
                    return;
                _activeKeys.Remove(context.Section);
                _cancellations.Remove(context.Section);
                if (!string.IsNullOrWhiteSpace(generated))
                {
                    _cachedKeys[context.Section] = context.CacheKey;
                    _cachedText[context.Section] = generated!;
                }
                shouldNotify = true;
            }
            if (shouldNotify) onReady?.Invoke(finalText);
        });
    }

    public void Cancel(InsightExplanationSection section)
    {
        CancellationTokenSource? source = null;
        lock (_gate)
        {
            if (_cancellations.Remove(section, out var existing)) source = existing;
            _activeKeys.Remove(section);
            _versions[section] = _versions.TryGetValue(section, out var version) ? version + 1 : 1;
        }
        if (source is not null)
        {
            try { source.Cancel(); } catch (ObjectDisposedException) { }
            source.Dispose();
        }
    }

    public void CancelAll()
    {
        List<CancellationTokenSource> sources;
        lock (_gate)
        {
            sources = [.. _cancellations.Values];
            _cancellations.Clear();
            _activeKeys.Clear();
            _cachedKeys.Clear();
            _cachedText.Clear();
            foreach (var section in (InsightExplanationSection[])Enum.GetValues(typeof(InsightExplanationSection)))
                _versions[section] = _versions.TryGetValue(section, out var version) ? version + 1 : 1;
        }
        foreach (var source in sources)
        {
            try { source.Cancel(); } catch (ObjectDisposedException) { }
            source.Dispose();
        }
    }
}
