using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls;

/// <summary>
/// 仪表设备功能页统一模板：命令收发控制台 + 仪表特有内容槽位 + 可折叠指令集目录。
/// </summary>
public partial class InstrumentFunctionPage : UserControl
{
    public static readonly DependencyProperty HeaderActionsProperty = DependencyProperty.Register(
        nameof(HeaderActions),
        typeof(object),
        typeof(InstrumentFunctionPage),
        new PropertyMetadata(null));

    public static readonly DependencyProperty DeviceContentProperty = DependencyProperty.Register(
        nameof(DeviceContent),
        typeof(object),
        typeof(InstrumentFunctionPage),
        new PropertyMetadata(null));

    public InstrumentFunctionPage()
    {
        InitializeComponent();
    }

    /// <summary>页头右侧附加操作区（如 TH9110 刷新按钮）。</summary>
    public object? HeaderActions
    {
        get => GetValue(HeaderActionsProperty);
        set => SetValue(HeaderActionsProperty, value);
    }

    /// <summary>仪表特有内容区（如 TH2690 查询卡片、TH9110 参数表）。</summary>
    public object? DeviceContent
    {
        get => GetValue(DeviceContentProperty);
        set => SetValue(DeviceContentProperty, value);
    }
}
