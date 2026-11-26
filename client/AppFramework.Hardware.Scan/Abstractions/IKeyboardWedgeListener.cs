// ============================================================================
//  文件：IKeyboardWedgeListener.cs
//  说明：USB 键盘仿真（Keyboard Wedge）扫码枪监听抽象。跨平台接缝：
//        Windows 侧由 KeyboardWedgeHookListener（WH_KEYBOARD_LL 旁路钩子）实现；
//        未来 Avalonia/Linux 迁移时可替换为 evdev 等按设备读取的实现，
//        ScanUtils / ScanDeviceBase / UsbScanClient 均不感知具体机制。
//        实现必须保证：旁路监听、绝不吞键（系统键盘行为不受影响）。
// ============================================================================

namespace AppFramework.Hardware.Scan.Abstractions
{
    /// <summary>
    /// USB 键盘仿真扫码枪监听器接口。
    /// </summary>
    public interface IKeyboardWedgeListener : IDisposable
    {
        /// <summary>
        /// 识别到一个完整条码（快速连击爆发 + Enter 收尾）。
        /// 在监听器内部线程上触发，订阅方须自行处理线程亲和。
        /// </summary>
        event Action<string>? BarcodeReceived;

        /// <summary>
        /// 监听器内部不可恢复错误（钩子回调异常等）。
        /// </summary>
        event Action<Exception>? Failure;

        /// <summary>是否正在监听（钩子已安装且消息泵存活）</summary>
        bool IsRunning { get; }

        /// <summary>
        /// 启动监听（安装钩子并在专用带消息泵的线程上旁路观察）。
        /// 安装失败抛出异常，由上层判定连接失败。
        /// </summary>
        void Start();

        /// <summary>停止监听（摘钩并退出消息泵线程，幂等）。</summary>
        void Stop();
    }
}
