using System.Threading;
using AppFramework.Rendering.Panels;

namespace AppFramework.Rendering.Tests.Panels;

/// <summary>
/// 老结构渲染的 DPI 口径护栏（<see cref="LegacyDpiContext"/>）。
///
/// 为什么值得测：老程序是不感知 DPI 的 .NET Framework WinForms，它的 631×928 工位面板在任何
/// 显示缩放比例下都按 96dpi 设计值布局（系统只做位图拉伸）。本程序是 WPF + PerMonitorV2，
/// 离屏渲染线程若沿用进程上下文，WinForms 的 DeviceDpi 与 SunnyUI 的 Graphics.DpiX 会拿到
/// 144/192，SunnyUI 据此把字号与内边距放大 1.5/2 倍，而模板里的控件矩形是 96dpi 设计像素 ——
/// 现场表现就是「截图里文字溢出控件、控件互相遮挡」。
///
/// 这里钉住「合成线程确实跑在 UNAWARE 上下文」，而不是靠肉眼比对导出的 PNG。
/// </summary>
public sealed class LegacyDpiContextTests
{
    [Fact]
    public void EnterUnaware_CompositorThreadBecomesDpiUnaware()
    {
        bool? unawareInsideScope = null;

        Thread thread = new(() =>
        {
            using (LegacyDpiContext.EnterUnaware())
            {
                unawareInsideScope = LegacyDpiContext.IsThreadUnaware;
            }
        })
        {
            IsBackground = true,
            Name = "DpiContextProbe",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "探测线程未在 10s 内结束");

        Assert.True(
            unawareInsideScope,
            "合成线程必须切到 96dpi 等价（DPI_AWARENESS_CONTEXT_UNAWARE）上下文：否则高 DPI 机器上控件与文字会错位");
    }
}
