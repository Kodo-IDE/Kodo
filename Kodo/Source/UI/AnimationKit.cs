// Licensed under the GNU GPL-v3.0
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using System;
using System.Linq;

namespace Kodo;

internal static class AnimationKit
{
    public static bool ReduceMotion { get; set; }

    public static void PresetFade(Visual target, double lift = 0)
    {
        if (target is null) return;
        if (ReduceMotion)
        {
            target.Opacity = 1d;
            target.RenderTransform = null;
            return;
        }
        target.Opacity = 0d;
        if (lift > 0)
            target.RenderTransform = PresetLift(lift);
    }

    public static ITransform? PresetLift(double distance) => Translation(0, distance);

    public static void FadeIn(Visual target, double durationMs = 170, double lift = 0)
    {
        if (target is null) return;
        if (ReduceMotion)
        {
            target.Opacity = 1d;
            target.RenderTransform = null;
            return;
        }
        EnsureOpacityTransition(target, TimeSpan.FromMilliseconds(durationMs));
        target.Opacity = 1d;
        if (lift <= 0) return;
        SlideUp(target, lift, durationMs + 40);
    }

    public static void FadeInFrom(Visual target, int durationMs = 170, double from = 0.15)
    {
        if (target is null) return;
        if (ReduceMotion)
        {
            target.Opacity = 1d;
            return;
        }
        RemoveOpacityTransition(target);
        target.Opacity = from;
        EnsureOpacityTransition(target, TimeSpan.FromMilliseconds(durationMs));
        target.Opacity = 1d;
    }

    public static void SlideUp(Visual target, double distance = 12, double durationMs = 220)
    {
        if (target is null) return;
        if (ReduceMotion)
        {
            target.RenderTransform = null;
            return;
        }
        RemoveTransformTransition(target);
        target.RenderTransform = Translation(0, distance);
        Dispatcher.UIThread.Post(() =>
        {
            EnsureTransformTransition(target, TimeSpan.FromMilliseconds(durationMs));
            target.RenderTransform = Translation(0, 0);
        }, DispatcherPriority.Render);
    }

    public static void EnableHoverLift(Avalonia.Controls.Primitives.TemplatedControl target,
        double distance = 1, double durationMs = 140)
    {
        if (target is null || ReduceMotion) return;
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var collection = target.Transitions ?? new Transitions();
        if (!collection.OfType<TransformOperationsTransition>().Any(t => t.Property == Visual.RenderTransformProperty))
            collection.Add(new TransformOperationsTransition
            {
                Property = Visual.RenderTransformProperty,
                Duration = duration,
                Easing = new CubicEaseOut(),
            });
        if (!collection.OfType<BrushTransition>().Any(t => t.Property == Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty))
            collection.Add(new BrushTransition
            {
                Property = Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty,
                Duration = duration,
            });
        if (!collection.OfType<BrushTransition>().Any(t => t.Property == Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty))
            collection.Add(new BrushTransition
            {
                Property = Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty,
                Duration = duration,
            });
        target.Transitions = collection;
        target.PointerEntered += (_, _) => target.RenderTransform = Translation(0, -distance);
        target.PointerExited += (_, _) => target.RenderTransform = Translation(0, 0);
    }

    public static void Pulse(Visual target, double dip = 0.5, int durationMs = 240)
        => PulseCore(target, dip, durationMs);

    public static void PulseSwap(Visual target, Action swap, double dip = 0.15, int durationMs = 280)
    {
        if (target is null) return;
        if (ReduceMotion)
        {
            swap();
            return;
        }
        EnsureOpacityTransition(target, TimeSpan.FromMilliseconds(130));
        target.Opacity = dip;
        var swapTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs / 2) };
        swapTimer.Tick += (_, _) =>
        {
            swapTimer.Stop();
            swap();
            target.Opacity = 1d;
        };
        swapTimer.Start();
    }
    public static void PulseAccent(Visual target, int durationMs = 260)
        => PulseCore(target, 0.4, durationMs);

    private static void PulseCore(Visual target, double dip, int durationMs)
    {
        if (target is null || ReduceMotion) return;
        if (target.Opacity < 1d) return;
        EnsureOpacityTransition(target, TimeSpan.FromMilliseconds(110));
        target.Opacity = dip;
        var restoreTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs) };
        restoreTimer.Tick += (_, _) =>
        {
            target.Opacity = 1d;
            restoreTimer.Stop();
        };
        restoreTimer.Start();
    }

    private static TransformOperations Translation(double x, double y)
    {
        var builder = new TransformOperations.Builder(1);
        builder.AppendTranslate(x, y);
        return builder.Build();
    }

    private static void EnsureOpacityTransition(Visual target, TimeSpan duration)
    {
        if (target.Transitions is { } transitions
            && transitions.OfType<DoubleTransition>().Any(t => t.Property == Visual.OpacityProperty))
            return;
        var collection = target.Transitions ?? new Transitions();
        collection.Add(new DoubleTransition
        {
            Property = Visual.OpacityProperty,
            Duration = duration,
            Easing = new CubicEaseOut(),
        });
        target.Transitions = collection;
    }

    private static void EnsureTransformTransition(Visual target, TimeSpan duration)
    {
        if (target.Transitions is { } transitions
            && transitions.OfType<TransformOperationsTransition>().Any(t => t.Property == Visual.RenderTransformProperty))
            return;
        var collection = target.Transitions ?? new Transitions();
        collection.Add(new TransformOperationsTransition
        {
            Property = Visual.RenderTransformProperty,
            Duration = duration,
            Easing = new CubicEaseOut(),
        });
        target.Transitions = collection;
    }

    private static void RemoveOpacityTransition(Visual target)
    {
        if (target.Transitions is not { } transitions) return;
        var kept = transitions
            .Where(t => t is not DoubleTransition x || x.Property != Visual.OpacityProperty)
            .ToArray();
        if (kept.Length == transitions.Count) return;
        var collection = new Transitions();
        foreach (var transition in kept)
            collection.Add(transition);
        target.Transitions = collection;
    }

    private static void RemoveTransformTransition(Visual target)
    {
        if (target.Transitions is not { } transitions) return;
        var kept = transitions
            .Where(t => t is not TransformOperationsTransition x || x.Property != Visual.RenderTransformProperty)
            .ToArray();
        if (kept.Length == transitions.Count) return;
        var collection = new Transitions();
        foreach (var transition in kept)
            collection.Add(transition);
        target.Transitions = collection;
    }
}
