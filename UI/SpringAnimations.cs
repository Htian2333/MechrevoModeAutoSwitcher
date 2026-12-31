using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace MechrevoModeSwitcher.UI;

/// <summary>Avalonia 过渡动画：统一 BackEaseOut 橡皮筋（spring overshoot）风格。</summary>
public static class SpringAnimations
{
    /// <summary>在窗口显示前预置入场初始状态，避免先亮起再归零造成闪烁。</summary>
    public static void PrepareEntrance(Control element, double fromScale = 0.95, double fromOffsetY = 10)
    {
        try
        {
            element.RenderTransformOrigin = RelativePoint.Center;
            element.Transitions = null;
            element.Opacity = 0;
            element.RenderTransform = TransformOperations.Parse(FormattableString.Invariant(
                $"scale({fromScale}) translateY({fromOffsetY}px)"));
        }
        catch
        {
            // 动画失败不影响显示。
        }
    }

    /// <summary>窗口 Show() 后启动已预置好的入场动画。</summary>
    public static void StartPreparedEntrance(Control element, int durationMs = 340)
    {
        try
        {
            element.RenderTransformOrigin = RelativePoint.Center;
            element.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(180),
                    Easing = new CubicEaseOut()
                },
                new TransformOperationsTransition
                {
                    Property = Visual.RenderTransformProperty,
                    Duration = TimeSpan.FromMilliseconds(durationMs),
                    Easing = new BackEaseOut()
                }
            };
            Dispatcher.UIThread.Post(() =>
            {
                element.Opacity = 1;
                element.RenderTransform = TransformOperations.Parse("scale(1) translateY(0px)");
            }, DispatcherPriority.Render);
        }
        catch
        {
            // 动画失败不影响显示。
        }
    }

    public static void PlayEntrance(Control element, double fromScale = 0.95, double fromOffsetY = 10, int durationMs = 340)
    {
        PrepareEntrance(element, fromScale, fromOffsetY);
        StartPreparedEntrance(element, durationMs);
    }

    public static void PlaySlide(Control element, double fromOffsetY = 10, int durationMs = 300)
    {
        try
        {
            element.RenderTransformOrigin = RelativePoint.Center;
            element.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(170),
                    Easing = new CubicEaseOut()
                },
                new TransformOperationsTransition
                {
                    Property = Visual.RenderTransformProperty,
                    Duration = TimeSpan.FromMilliseconds(durationMs),
                    Easing = new BackEaseOut()
                }
            };
            element.Opacity = 0;
            element.RenderTransform = TransformOperations.Parse(FormattableString.Invariant(
                $"translateY({fromOffsetY}px)"));
            Dispatcher.UIThread.Post(() =>
            {
                element.Opacity = 1;
                element.RenderTransform = TransformOperations.Parse("translateY(0px)");
            }, DispatcherPriority.Render);
        }
        catch
        {
            // ignore
        }
    }
}
