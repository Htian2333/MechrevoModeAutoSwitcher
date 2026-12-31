using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace MechrevoModeSwitcher.Notifications;

/// <summary>
/// 应用自绘通知窗：右下角紧凑卡片（286×56），入场/收回统一橡皮筋（BackEaseOut）动效；
/// 完全展示后按设定的停留时长（默认 1.5 秒）再收回，新通知复用同一窗口覆盖旧通知并重新计时。
/// </summary>
public sealed class NotificationWindow : Window
{
    private const double CardWidth = 286;
    private const double CardHeight = 56;

    /// <summary>透明画布边距：为 BackEaseOut 橡皮筋回弹预留溢出空间，避免超出窗口被裁成方角；同时作为卡片距屏幕边缘的留白。</summary>
    private const double CanvasPadding = 16;

    private const int EnterDurationMs = 300;
    private const int ExitDurationMs = 220;

    /// <summary>完整展示停留时长（毫秒），由设置项控制，默认 1500。</summary>
    public int HoldDurationMs { get; set; } = 1500;

    private static readonly IBrush TitleDefaultBrush = new SolidColorBrush(Color.Parse("#F2F5FA"));
    private static readonly IBrush TitleSuccessBrush = new SolidColorBrush(Color.Parse("#3AD6A4"));
    private static readonly IBrush TitleDangerBrush = new SolidColorBrush(Color.Parse("#FF6B7A"));

    private readonly Border _root;
    private readonly TextBlock _title;
    private readonly TextBlock _subtitle;
    private CancellationTokenSource? _sequenceCts;
    private bool _closed;

    public NotificationWindow()
    {
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        Width = CardWidth + CanvasPadding * 2;
        Height = CardHeight + CanvasPadding * 2;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _title = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#F2F5FA")),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _subtitle = new TextBlock
        {
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.Parse("#A7B3C6")),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
            IsVisible = false
        };
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center
        };
        textStack.Children.Add(_title);
        textStack.Children.Add(_subtitle);

        var iconTile = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.Parse("#2E5B8CFF")),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "⚡",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.Parse("#5B8CFF")),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 9
        };
        grid.Children.Add(iconTile);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        _root = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Color.Parse("#FF1A2130")),
            BorderBrush = new SolidColorBrush(Color.Parse("#26FFFFFF")),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
            RenderTransformOrigin = RelativePoint.Center,
            Child = grid
        };
        Content = _root;

        Closed += (_, _) =>
        {
            _closed = true;
            CancelSequence();
        };
    }

    public void ShowNotification(string message, string? subtitle, NotificationTone tone = NotificationTone.Default)
    {
        if (_closed)
        {
            return;
        }
        CancelSequence();
        _title.Text = message;
        _title.Foreground = tone switch
        {
            NotificationTone.Success => TitleSuccessBrush,
            NotificationTone.Danger => TitleDangerBrush,
            _ => TitleDefaultBrush
        };
        var hasSubtitle = !string.IsNullOrWhiteSpace(subtitle);
        _subtitle.Text = hasSubtitle ? subtitle : "";
        _subtitle.IsVisible = hasSubtitle;

        var cts = new CancellationTokenSource();
        _sequenceCts = cts;

        if (!IsVisible)
        {
            _root.Transitions = null;
            _root.Opacity = 0;
            _root.RenderTransform = TransformOperations.Parse("scale(0.96) translateY(8px)");
            _root.Transitions = CreateEnterTransitions();
            Show();
            PositionBottomRight();
            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested || _closed)
                {
                    return;
                }
                _root.Opacity = 1;
                _root.RenderTransform = TransformOperations.Parse("scale(1) translateY(0px)");
            }, DispatcherPriority.Render);
        }
        else
        {
            _root.Transitions = CreateEnterTransitions();
            _root.Opacity = 1;
            _root.RenderTransform = TransformOperations.Parse("scale(1)");
        }

        _ = RunSequenceAsync(cts, HoldDurationMs);
    }

    private static Transitions CreateEnterTransitions() => new()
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
            Duration = TimeSpan.FromMilliseconds(EnterDurationMs),
            Easing = new BackEaseOut()
        }
    };

    private static Transitions CreateExitTransitions() => new()
    {
        new DoubleTransition
        {
            Property = Visual.OpacityProperty,
            Duration = TimeSpan.FromMilliseconds(180),
            Easing = new CubicEaseIn()
        },
        new TransformOperationsTransition
        {
            Property = Visual.RenderTransformProperty,
            Duration = TimeSpan.FromMilliseconds(ExitDurationMs),
            Easing = new CubicEaseIn()
        }
    };

    private async Task RunSequenceAsync(CancellationTokenSource cts, int holdMs)
    {
        var token = cts.Token;
        try
        {
            // 等待入场动画结束 → 完整展示停留 holdMs → 收回动画 → 隐藏。
            await Task.Delay(EnterDurationMs, token).ConfigureAwait(false);
            await Task.Delay(holdMs, token).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || _closed)
                {
                    return;
                }
                _root.Transitions = CreateExitTransitions();
                _root.Opacity = 0;
                _root.RenderTransform = TransformOperations.Parse("scale(0.97) translateY(6px)");
            });
            await Task.Delay(ExitDurationMs, token).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || _closed)
                {
                    return;
                }
                if (ReferenceEquals(_sequenceCts, cts))
                {
                    _sequenceCts = null;
                    Hide();
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // 动画/生命周期异常不影响主流程。
        }
        finally
        {
            cts.Dispose();
        }
    }

    private void CancelSequence()
    {
        var old = _sequenceCts;
        _sequenceCts = null;
        try
        {
            old?.Cancel();
        }
        catch
        {
            // ignore
        }
    }

    private void PositionBottomRight()
    {
        try
        {
            var screen = Screens.Primary ?? Screens.ScreenFromWindow(this);
            if (screen == null)
            {
                return;
            }
            var area = screen.WorkingArea;
            var scale = screen.Scaling <= 0 ? 1.0 : screen.Scaling;
            var widthPx = (int)Math.Round(Width * scale);
            var heightPx = (int)Math.Round(Height * scale);
            // 透明画布已含 CanvasPadding，窗口贴齐工作区右下角即可让卡片距屏幕边缘保持该留白。
            var x = Math.Max(area.X, area.Right - widthPx);
            var y = Math.Max(area.Y, area.Bottom - heightPx);
            Position = new PixelPoint(x, y);
        }
        catch
        {
            // ignore
        }
    }

    public void CloseSafely()
    {
        if (_closed)
        {
            return;
        }
        CancelSequence();
        try
        {
            Close();
        }
        catch
        {
            // ignore
        }
    }
}
