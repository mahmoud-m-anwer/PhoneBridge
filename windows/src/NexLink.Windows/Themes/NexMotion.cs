using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NexLink.Core.Models;
using Point = System.Windows.Point;

namespace NexLink.Windows.Themes;

/// <summary>
/// GPU-composited motion & choreography primitives for NEXLINK Windows.
/// Built strictly on RenderTransform (ScaleTransform / TranslateTransform) and Opacity
/// so layout and paint are never triggered mid-animation, with full reduced-motion support.
/// </summary>
public static class NexMotion
{
    // Equivalent punch to cubic-bezier(0.23, 1, 0.32, 1) — fast initial velocity, smooth settle, zero ease-in lag.
    private static readonly IEasingFunction StrongEaseOut = CreateFrozenQuinticOut();
    private static readonly IEasingFunction GentleSine = CreateFrozenSineInOut();

    public static bool IsReducedMotion(AnimationIntensity intensity) =>
        intensity == AnimationIntensity.Off || !SystemParameters.ClientAreaAnimation;

    public static double ScaleDurationMs(double baseMs, AnimationIntensity intensity) => intensity switch
    {
        AnimationIntensity.Off => 0,
        AnimationIntensity.Subtle => Math.Max(90, baseMs * 0.72),
        AnimationIntensity.Fluid => baseMs * 1.18,
        _ => baseMs
    };

    /// <summary>
    /// One-entrance-per-container route switch (sub-240ms, interruptible via SnapshotAndReplace).
    /// Never animates layout properties; collapses movement under reduced motion.
    /// </summary>
    public static void PlayViewEntrance(UIElement? view, AnimationIntensity intensity)
    {
        if (view is null) return;

        if (IsReducedMotion(intensity))
        {
            view.BeginAnimation(UIElement.OpacityProperty, null);
            view.Opacity = 1.0;
            ResetTranslate(view);
            return;
        }

        double ms = ScaleDurationMs(195, intensity);
        double offsetY = intensity == AnimationIntensity.Subtle ? 4.0 : 8.0;

        var translate = EnsureTranslateTransform(view);
        view.Opacity = 0.0;
        translate.Y = offsetY;

        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = StrongEaseOut
        };
        var slide = new DoubleAnimation(offsetY, 0.0, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = StrongEaseOut
        };

        view.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        translate.BeginAnimation(TranslateTransform.YProperty, slide, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Smooth architectural morph when switching between the 9 themes / 5 shell topologies.
    /// Starts from 0.992 scale (never scale(0)) + 0.74 opacity to bridge topology shifts cleanly.
    /// </summary>
    public static void PlayThemeMorph(FrameworkElement? shellRoot, AnimationIntensity intensity)
    {
        if (shellRoot is null || IsReducedMotion(intensity)) return;

        double ms = ScaleDurationMs(215, intensity);
        shellRoot.RenderTransformOrigin = new Point(0.5, 0.5);
        var (_, scale) = EnsureTranslateAndScale(shellRoot);

        var fade = new DoubleAnimation(0.74, 1.0, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = StrongEaseOut
        };
        var sx = new DoubleAnimation(0.992, 1.0, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = StrongEaseOut
        };
        var sy = new DoubleAnimation(0.992, 1.0, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = StrongEaseOut
        };

        shellRoot.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Centered modal entrance (Onboarding & SAS Pairing): 0.95 -> 1.0 scale + 0 -> 1 opacity in 220ms ease-out.
    /// </summary>
    public static void PlayModalEntrance(FrameworkElement? modalCard, AnimationIntensity intensity)
    {
        if (modalCard is null) return;

        if (IsReducedMotion(intensity))
        {
            modalCard.Opacity = 1.0;
            return;
        }

        double ms = ScaleDurationMs(220, intensity);
        modalCard.RenderTransformOrigin = new Point(0.5, 0.5);
        var (translate, scale) = EnsureTranslateAndScale(modalCard);

        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };
        var slide = new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };
        var sx = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };
        var sy = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };

        modalCard.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        translate.BeginAnimation(TranslateTransform.YProperty, slide, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Ephemeral bottom-right toast entrance: 12px rise + fade in 205ms ease-out.
    /// </summary>
    public static void PlayToastEntrance(FrameworkElement? toastCard, AnimationIntensity intensity)
    {
        if (toastCard is null) return;

        if (IsReducedMotion(intensity))
        {
            toastCard.Opacity = 1.0;
            return;
        }

        double ms = ScaleDurationMs(205, intensity);
        var translate = EnsureTranslateTransform(toastCard);

        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };
        var slide = new DoubleAnimation(12.0, 0.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };

        toastCard.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        translate.BeginAnimation(TranslateTransform.YProperty, slide, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Desktop overlay slide-in from right screen edge (Notification Banner & Incoming Call Window).
    /// </summary>
    public static void PlayOverlayEntrance(FrameworkElement? rootCard, AnimationIntensity intensity)
    {
        if (rootCard is null) return;

        if (IsReducedMotion(intensity))
        {
            rootCard.Opacity = 1.0;
            return;
        }

        double ms = ScaleDurationMs(235, intensity);
        rootCard.RenderTransformOrigin = new Point(0.5, 0.5);
        var (translate, scale) = EnsureTranslateAndScale(rootCard);

        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };
        var slideX = new DoubleAnimation(22.0, 0.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };
        var sx = new DoubleAnimation(0.965, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };
        var sy = new DoubleAnimation(0.965, 1.0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = StrongEaseOut };

        rootCard.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        translate.BeginAnimation(TranslateTransform.XProperty, slideX, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Non-uniform staggered wave for initial Overview load (Lead: 0ms/10px, Support 1: 55ms/7px, Support 2: 95ms/5px).
    /// Shrinking gaps (55ms -> 40ms) prevent robotic metronome pacing; total settles in ~305ms without blocking input.
    /// </summary>
    public static void PlayOverviewStaggerWave(
        UIElement? leadHero,
        UIElement? supportDropZone,
        UIElement? supportActivityGrid,
        AnimationIntensity intensity)
    {
        if (IsReducedMotion(intensity))
        {
            foreach (var el in new[] { leadHero, supportDropZone, supportActivityGrid })
            {
                if (el is not null) el.Opacity = 1.0;
            }
            return;
        }

        AnimateStaggerStep(leadHero, delayMs: 0, durationMs: ScaleDurationMs(240, intensity), risePx: 10.0);
        AnimateStaggerStep(supportDropZone, delayMs: 55, durationMs: ScaleDurationMs(220, intensity), risePx: 7.0);
        AnimateStaggerStep(supportActivityGrid, delayMs: 95, durationMs: ScaleDurationMs(210, intensity), risePx: 5.0);
    }

    /// <summary>
    /// Gentle pulse ring for active incoming cellular calls.
    /// </summary>
    public static void StartCallRingPulse(FrameworkElement? badge, AnimationIntensity intensity)
    {
        if (badge is null || IsReducedMotion(intensity)) return;

        badge.RenderTransformOrigin = new Point(0.5, 0.5);
        var (_, scale) = EnsureTranslateAndScale(badge);

        var pulse = new DoubleAnimation(1.0, 1.07, TimeSpan.FromMilliseconds(850))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = GentleSine
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    private static void AnimateStaggerStep(UIElement? element, double delayMs, double durationMs, double risePx)
    {
        if (element is null) return;

        var translate = EnsureTranslateTransform(element);
        element.Opacity = 0.0;
        translate.Y = risePx;

        var begin = TimeSpan.FromMilliseconds(delayMs);
        var dur = new Duration(TimeSpan.FromMilliseconds(durationMs));

        var fade = new DoubleAnimation(0.0, 1.0, dur)
        {
            BeginTime = begin,
            EasingFunction = StrongEaseOut,
            FillBehavior = FillBehavior.HoldEnd
        };
        var rise = new DoubleAnimation(risePx, 0.0, dur)
        {
            BeginTime = begin,
            EasingFunction = StrongEaseOut,
            FillBehavior = FillBehavior.HoldEnd
        };

        element.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        translate.BeginAnimation(TranslateTransform.YProperty, rise, HandoffBehavior.SnapshotAndReplace);
    }

    private static TranslateTransform EnsureTranslateTransform(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform tt && !tt.IsFrozen)
            return tt;

        if (element.RenderTransform is TransformGroup tg && !tg.IsFrozen)
        {
            var existing = tg.Children.OfType<TranslateTransform>().FirstOrDefault();
            if (existing is not null) return existing;
        }

        var fresh = new TranslateTransform(0, 0);
        element.RenderTransform = fresh;
        return fresh;
    }

    private static (TranslateTransform Translate, ScaleTransform Scale) EnsureTranslateAndScale(UIElement element)
    {
        if (element.RenderTransform is TransformGroup tg && !tg.IsFrozen)
        {
            var t = tg.Children.OfType<TranslateTransform>().FirstOrDefault();
            var s = tg.Children.OfType<ScaleTransform>().FirstOrDefault();
            if (t is not null && s is not null)
                return (t, s);
        }

        var translate = new TranslateTransform(0, 0);
        var scale = new ScaleTransform(1, 1);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        element.RenderTransform = group;
        return (translate, scale);
    }

    private static void ResetTranslate(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform tt && !tt.IsFrozen)
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            tt.X = 0;
            tt.Y = 0;
        }
    }

    private static IEasingFunction CreateFrozenQuinticOut()
    {
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static IEasingFunction CreateFrozenSineInOut()
    {
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        ease.Freeze();
        return ease;
    }
}
