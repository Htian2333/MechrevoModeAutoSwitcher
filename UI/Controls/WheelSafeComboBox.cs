using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace MechrevoModeSwitcher.UI.Controls;

/// <summary>
/// 禁用鼠标滚轮修改选项的 ComboBox：关闭时不处理滚轮事件，使外层滚动区域可正常滚动页面；
/// 下拉列表打开时拦截窗口内的滚轮事件，避免滚动后方列表。
/// </summary>
public sealed class WheelSafeComboBox : ComboBox
{
    private TopLevel? _wheelBlockerHost;

    public WheelSafeComboBox()
    {
        DropDownOpened += (_, _) => AttachWheelBlocker();
        DropDownClosed += (_, _) => DetachWheelBlocker();
        DetachedFromVisualTree += (_, _) => DetachWheelBlocker();
    }

    /// <summary>复用 ComboBox 的 Fluent 主题与 styles（ComboBox.cardsel 等）。</summary>
    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        // 不调用 base.OnPointerWheelChanged，避免聚焦状态下滚轮切换选中项；关闭时事件继续冒泡给外层 ScrollViewer。
        if (IsDropDownOpen)
        {
            e.Handled = true;
        }
    }

    private void AttachWheelBlocker()
    {
        DetachWheelBlocker();
        _wheelBlockerHost = TopLevel.GetTopLevel(this);
        _wheelBlockerHost?.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnHostPointerWheelChanged,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
    }

    private void DetachWheelBlocker()
    {
        var host = _wheelBlockerHost;
        _wheelBlockerHost = null;
        host?.RemoveHandler(InputElement.PointerWheelChangedEvent, OnHostPointerWheelChanged);
    }

    private void OnHostPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (IsDropDownOpen)
        {
            e.Handled = true;
        }
    }
}
