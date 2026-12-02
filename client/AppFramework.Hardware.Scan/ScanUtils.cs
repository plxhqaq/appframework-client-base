using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Scan.Abstractions;
using AppFramework.Hardware.Scan.Usb;

namespace AppFramework.Hardware.Scan
{
    public class ScanUtils
    {
        #region 私有

        #region 串口
        private SerialPort? serialPort;
        private bool SerialPortConnectFlag = false;
        private readonly int SerialPortDelayTime = 50;

        // G4-7: 帧累积状态机（替代 Thread.Sleep 单次读取）
        private readonly List<byte> _frameBuffer = [];
        private readonly object _frameLock = new();
        private System.Timers.Timer? _frameTimeoutTimer;
        private static readonly byte[] FrameTerminators = [0x0D, 0x0A, 0x03]; // CR / LF / ETX

        private void SerialPortClose()
        {
            if (serialPort != null && serialPort.IsOpen)
            {
                serialPort.Close();
            }
        }

        private void SerialPortOpen()
        {
            if (serialPort != null && !serialPort.IsOpen)
            {
                serialPort.Open();
            }
        }

        private void SerialPortDispose()
        {
            SerialPortClose();
            serialPort?.Dispose();
            serialPort = null;
        }

        private void SerialPort_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            try
            {
                // G4-7: 读取当前可用字节并追加到帧缓冲区，不再 Thread.Sleep
                int num = serialPort?.BytesToRead ?? 0;
                if (num <= 0) return;
                byte[] chunk = new byte[num];
                serialPort?.Read(chunk, 0, num);

                bool frameComplete = false;
                lock (_frameLock)
                {
                    _frameBuffer.AddRange(chunk);
                    // 检测终止符
                    foreach (byte terminator in FrameTerminators)
                    {
                        if (chunk.Contains(terminator))
                        {
                            frameComplete = true;
                            break;
                        }
                    }
                }

                if (frameComplete)
                {
                    FlushFrame();
                }
                else
                {
                    // 重启超时计时器：帧尾缺失时在延迟后强制提交
                    ResetFrameTimeout();
                }
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, new ScanErrorMessage
                {
                    OccurredTime = DateTime.Now,
                    ScannerType = ScannerType.SerialPort,
                    Exception = ex,
                    Message = ex.Message
                });
                SerialPortConnectFlag = false;
                SerialPortClose();
            }
        }

        /// <summary>G4-7: 将缓冲区内容作为一帧发出</summary>
        private void FlushFrame()
        {
            byte[] frame;
            lock (_frameLock)
            {
                if (_frameBuffer.Count == 0) return;
                frame = _frameBuffer.ToArray();
                _frameBuffer.Clear();
            }
            _frameTimeoutTimer?.Stop();

            byte[] payload = StripFrameTerminators(frame);

            StringBuilder sb = new(payload.Length * 3);
            foreach (byte b in payload)
                sb.Append(b.ToString("X2")).Append(' ');

            ScanReceiveData scanReceiveData = new()
            {
                Data = Encoding.ASCII.GetString(payload),
                BytesData = payload,
                ASCIIStringData = Encoding.ASCII.GetString(payload),
                HEXStringData = sb.ToString().TrimEnd(),
                Result = Encoding.ASCII.GetString(payload),
                ScannerType = ScannerType.SerialPort,
                ReceiveTime = DateTime.Now
            };
            DataReceived?.Invoke(this, scanReceiveData);
        }

        /// <summary>G4-7: 重置帧超时计时器（无终止符时延迟提交）</summary>
        private void ResetFrameTimeout()
        {
            _frameTimeoutTimer ??= new System.Timers.Timer();
            _frameTimeoutTimer.Interval = SerialPortDelayTime > 0 ? SerialPortDelayTime : 50;
            _frameTimeoutTimer.AutoReset = false;
            _frameTimeoutTimer.Elapsed += (_, _) => FlushFrame();
            _frameTimeoutTimer.Stop();
            _frameTimeoutTimer.Start();
        }

        /// <summary>G4-8: 纯函数——剥除帧尾终止符（CR/LF/ETX），便于单元测试</summary>
        internal static byte[] StripFrameTerminators(byte[] frame)
        {
            int end = frame.Length;
            while (end > 0 && (frame[end - 1] == 0x0D || frame[end - 1] == 0x0A || frame[end - 1] == 0x03))
                end--;
            return end < frame.Length ? frame[..end] : frame;
        }
        #endregion

        #region 网口客户端
        private Socket? socketCore;
        private bool EthernetClientConnectFlag = false;
        private readonly EthernetIPModel EthernetClientModel = new("", -1, SocketConnectType.Client, 2048, Encoding.ASCII);

        private void ReceiveCallBack(IAsyncResult ar)
        {
            // 始终以本次回调关联的 socket 为准：重连替换 socketCore 后，旧 socket 的在途回调
            // 不得向新 socket 续提接收（否则双接收链争用同一缓冲）
            Socket? socket = ar.AsyncState as Socket;
            if (socket is null || !EthernetClientConnectFlag)
            {
                return;
            }

            int length;
            try
            {
                length = socket.EndReceive(ar);
            }
            catch (Exception ex)
            {
                ReportEthernetClientError(ex);
                return; // 异常后绝不续提：终止回调链
            }

            // 0 字节 = 对端正常关闭（FIN）。已关闭的 socket 上再提 BeginReceive 会同步立即
            // 回调并再次返回 0，形成“回调→续提→同步回调”无限递归 → StackOverflowException
            if (length == 0)
            {
                ReportEthernetClientError(new Exception("网口扫码枪连接已被对端关闭（服务端停止或链路断开）"));
                return;
            }

            // 先同步拷贝再处理：若先续提接收，新帧可能在拷贝前覆写共享缓冲
            byte[] data = new byte[length];
            Array.Copy(EthernetClientModel.Buffer, 0, data, 0, length);

            // 缓冲仍空闲时续提下一次接收（提交失败同样视为断链，不再递归）
            try
            {
                socket.BeginReceive(EthernetClientModel.Buffer, 0, EthernetClientModel.Buffersize, SocketFlags.None, ReceiveCallBack, socket);
            }
            catch (Exception ex)
            {
                ReportEthernetClientError(ex);
                return;
            }

            try
            {
                StringBuilder stringBuilder = new();
                foreach (byte b in data)
                {
                    stringBuilder.Append(b.ToString("X2") + ' ');
                }
                ScanReceiveData scanReceiveData = new()
                {
                    // 通用返回
                    Data = EthernetClientModel.Encoding.GetString(data),
                    // 字节数组
                    BytesData = data,
                    // ASCII字符串
                    ASCIIStringData = EthernetClientModel.Encoding.GetString(data),
                    // 16进制字符串
                    HEXStringData = stringBuilder.ToString(),
                    // 扫码通用返回
                    Result = EthernetClientModel.Encoding.GetString(data),
                    // 其他返回
                    ScannerType = ScannerType.EthernetClient,
                    ReceiveTime = DateTime.Now
                };
                // 触发事件
                DataReceived?.Invoke(this, scanReceiveData);
            }
            catch (Exception ex)
            {
                // 数据处理异常不终止接收链（已续提），仅上报
                ErrorOccurred?.Invoke(this, new ScanErrorMessage
                {
                    OccurredTime = DateTime.Now,
                    ScannerType = ScannerType.EthernetClient,
                    Exception = ex,
                    Message = ex.Message
                });
            }
        }

        /// <summary>网口客户端链路异常上报：翻连接标志并通知上层（调用后不再续提接收）</summary>
        private void ReportEthernetClientError(Exception ex)
        {
            EthernetClientConnectFlag = false;
            ErrorOccurred?.Invoke(this, new ScanErrorMessage
            {
                OccurredTime = DateTime.Now,
                ScannerType = ScannerType.EthernetClient,
                Exception = ex,
                Message = ex.Message
            });
        }
        #endregion

        #region USB
        private bool USBConnectFlag = false;

        /// <summary>键盘仿真监听器（仅 USB 通道构造时非空；跨平台迁移时替换实现）</summary>
        private readonly IKeyboardWedgeListener? _wedgeListener;

        /// <summary>
        /// Wedge 监听器抛出的完整条码 → 统一扫码接收事件（在监听器内部线程上执行）。
        /// 处理异常只置标志并上报，不在回调线程内 Stop 监听器（防自 join 死锁）。
        /// </summary>
        private void OnWedgeBarcodeReceived(string barcode)
        {
            try
            {
                // 处理数据
                byte[] data = Encoding.ASCII.GetBytes(barcode);
                StringBuilder stringBuilder = new(data.Length * 3);
                foreach (byte b in data)
                {
                    stringBuilder.Append(b.ToString("X2") + ' ');
                }
                ScanReceiveData scanReceiveData = new()
                {
                    // 通用返回
                    Data = barcode,
                    // 字节数组
                    BytesData = data,
                    // ASCII字符串
                    ASCIIStringData = barcode,
                    // 16进制字符串
                    HEXStringData = stringBuilder.ToString(),
                    // 扫码通用返回
                    Result = barcode,
                    // 其他返回
                    ScannerType = ScannerType.USB,
                    ReceiveTime = DateTime.Now
                };
                // 触发事件
                DataReceived?.Invoke(this, scanReceiveData);
            }
            catch (Exception ex)
            {
                USBConnectFlag = false;
                ErrorOccurred?.Invoke(this, new ScanErrorMessage
                {
                    OccurredTime = DateTime.Now,
                    ScannerType = ScannerType.USB,
                    Exception = ex,
                    Message = ex.Message
                });
            }
        }

        /// <summary>监听器内部不可恢复错误（钩子回调异常）：上报并落下连接标志</summary>
        private void OnWedgeFailure(Exception ex)
        {
            USBConnectFlag = false;
            ErrorOccurred?.Invoke(this, new ScanErrorMessage
            {
                OccurredTime = DateTime.Now,
                ScannerType = ScannerType.USB,
                Exception = ex,
                Message = ex.Message
            });
        }
        #endregion

        #region 网口独立触发通道
        // 部分网口枪收发分离：条码经接收连接推送，触发指令需走另一条 TCP 连接。
        // 触发通道支持两种角色：客户端（本机连接扫码枪触发端口）与服务器（扫码枪接入本机，
        // 发送时向全部在线触发客户端广播）。未配置触发端点时，发送继续走接收连接，行为不变。
        private readonly EthernetIPModel? _triggerModel;
        private Socket? triggerSocket;
        private Socket? triggerListenSocket;
        private readonly List<Socket> triggerClients = [];
        private CancellationTokenSource? _triggerServerCts;
        private readonly object _triggerLock = new();
        private bool _triggerFailureReported;
        private int _triggerAttemptsUsed;

        /// <summary>单次触发发送最多尝试次数（含首次；对端握手后立即关闭时靠重建连接自愈）</summary>
        private const int TriggerSendAttempts = 3;

        /// <summary>触发发送重试间隔（毫秒）</summary>
        private const int TriggerRetryBackoffMs = 100;

        /// <summary>新建触发连接后等待可写的最长时间（微秒）</summary>
        private const int TriggerConnectWritablePollUs = 200_000;

        /// <summary>触发通道是否已配置（仅网口枪可能启用）</summary>
        private bool HasSeparateTriggerChannel =>
            _triggerModel is not null
            && (ScannerType == ScannerType.EthernetClient || ScannerType == ScannerType.EthernetServer);

        /// <summary>
        /// 优先走独立触发通道发送；未配置返回 false，调用方继续走接收连接原路径。
        /// 客户端角色失败只记一次日志并断开缓存连接，下个触发周期自动重连；
        /// 服务器角色向全部在线触发客户端广播。
        /// </summary>
        private bool TrySendViaTriggerChannel(byte[] bytes)
        {
            if (!HasSeparateTriggerChannel || bytes.Length == 0)
            {
                return false;
            }

            if (_triggerModel!.SocketConnectType == SocketConnectType.Server)
            {
                SendViaTriggerServer(bytes);
            }
            else
            {
                SendViaTriggerClient(bytes);
            }

            return true;
        }

        /// <summary>
        /// 客户端角色：复用随扫码枪接收连接建立的长连接发送；发送时发现断链则重建，
        /// 失败仅记一次日志，下个触发周期重试。
        /// </summary>
        private void SendViaTriggerClient(byte[] bytes)
        {
            lock (_triggerLock)
            {
                try
                {
                    SendWithTriggerReconnectLocked(bytes);
                    if (_triggerFailureReported)
                    {
                        _triggerFailureReported = false;
                        AppLogger.Info($"扫码枪独立触发连接已恢复（{_triggerModel}）", "Scanner", category: LogCategory.Device);
                    }
                }
                catch (Exception ex)
                {
                    CloseTriggerSocketLocked();
                    if (!_triggerFailureReported)
                    {
                        _triggerFailureReported = true;
                        string reason = ex is SocketException socketEx
                            ? $"{socketEx.SocketErrorCode}（{ex.Message}）"
                            : ex.Message;
                        string attempts = _triggerAttemptsUsed > 1
                            ? $"（本次已重建连接并重试 {_triggerAttemptsUsed} 次）"
                            : string.Empty;
                        AppLogger.Error(
                            $"扫码枪独立触发连接失败（{_triggerModel}），将按触发周期重连重试：{reason}{attempts}",
                            ex,
                            "Scanner",
                            category: LogCategory.Device);
                    }
                }
            }
        }

        /// <summary>
        /// 发送并自愈：扫码枪可能在处理完指令后主动关闭触发连接，而 Socket.Connected 仍是
        /// 上次操作的粘滞值；发前探测到对端已关闭、或连接刚建立即被对端收掉（NotConnected）
        /// 时，按短退避重建连接重发，最多 <see cref="TriggerSendAttempts"/> 次。
        /// </summary>
        private void SendWithTriggerReconnectLocked(byte[] bytes)
        {
            ExceptionDispatchInfo? last = null;
            _triggerAttemptsUsed = 0;
            for (int attempt = 1; attempt <= TriggerSendAttempts; attempt++)
            {
                _triggerAttemptsUsed = attempt;
                try
                {
                    Socket socket = GetOrConnectTriggerSocketLocked();
                    try
                    {
                        socket.Send(bytes);
                        return;
                    }
                    catch (Exception ex) when (IsStaleTriggerConnection(ex))
                    {
                        // 缓存连接已断：立即丢弃，进入下一轮重建
                        CloseTriggerSocketLocked();
                        last = ExceptionDispatchInfo.Capture(ex);
                    }
                }
                catch (Exception ex) when (IsStaleTriggerConnection(ex))
                {
                    // 新建连接刚完成就不可用（对端握手后立刻关闭）：同属可重试
                    last = ExceptionDispatchInfo.Capture(ex);
                }

                if (attempt < TriggerSendAttempts)
                {
                    Thread.Sleep(TriggerRetryBackoffMs);
                }
            }
            last!.Throw();
        }

        /// <summary>断链类错误（对端关闭/复位/中止/已关闭方向）：重建连接后重发可自愈</summary>
        private static bool IsStaleTriggerConnection(Exception ex) => ex switch
        {
            ObjectDisposedException => true,
            SocketException socketEx => socketEx.SocketErrorCode is
                SocketError.NotConnected or
                SocketError.ConnectionReset or
                SocketError.ConnectionAborted or
                SocketError.Shutdown or
                SocketError.Disconnecting,
            _ => false
        };

        /// <summary>探测缓存连接是否已被对端关闭（FIN 后 Poll 可读且无待收数据）</summary>
        private static bool IsPeerClosed(Socket socket)
        {
            try
            {
                return socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>服务器角色：向全部在线触发客户端广播；无连接/单台失败只记提示，不中断其余</summary>
        private void SendViaTriggerServer(byte[] bytes)
        {
            lock (_triggerLock)
            {
                if (triggerClients.Count == 0)
                {
                    if (!_triggerFailureReported)
                    {
                        _triggerFailureReported = true;
                        AppLogger.Warn(
                            $"扫码枪独立触发服务端 {_triggerModel} 当前无在线连接，等待扫码枪接入",
                            "Scanner",
                            category: LogCategory.Device);
                    }
                    return;
                }

                foreach (Socket client in triggerClients.ToList())
                {
                    string endpoint;
                    try
                    {
                        endpoint = client.RemoteEndPoint?.ToString() ?? "未知";
                    }
                    catch (Exception)
                    {
                        endpoint = "未知";
                    }

                    try
                    {
                        client.Send(bytes);
                    }
                    catch (Exception ex)
                    {
                        triggerClients.Remove(client);
                        try
                        {
                            client.Dispose();
                        }
                        catch (Exception)
                        {
                            // 释放失败忽略
                        }
                        AppLogger.Warn(
                            $"扫码枪独立触发服务端向 {endpoint} 发送失败：{ex.Message}",
                            "Scanner",
                            category: LogCategory.Device);
                    }
                }
            }
        }

        /// <summary>
        /// 服务器角色启动监听（Start/StartAsync 调用；客户端角色为无操作）。
        /// Accept 循环常驻后台，扫码枪接入后加入广播表；Stop/Dispose 时由 CloseTriggerChannel 收口。
        /// </summary>
        private void StartTriggerServer()
        {
            if (_triggerModel is null || _triggerModel.SocketConnectType != SocketConnectType.Server)
            {
                return;
            }

            lock (_triggerLock)
            {
                if (triggerListenSocket is not null)
                {
                    return;
                }

                if (!IPAddress.TryParse(_triggerModel.IP, out IPAddress? address))
                {
                    throw new SocketException((int)SocketError.AddressNotAvailable);
                }

                Socket listener = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    listener.Bind(new IPEndPoint(address, _triggerModel.Port));
                    listener.Listen(10);
                }
                catch
                {
                    listener.Dispose();
                    throw;
                }

                triggerListenSocket = listener;
                _triggerServerCts = new CancellationTokenSource();
                CancellationToken token = _triggerServerCts.Token;
                Task.Run(() => AcceptTriggerClients(listener, token), token);
            }
        }

        /// <summary>
        /// 客户端角色：随扫码枪接收连接建立时预连触发端口（长连接，随接收连接生命周期关闭）。
        /// 连接失败只记一次告警，不阻断接收链路；后续触发发送会按需重连自愈。
        /// </summary>
        private void StartTriggerClient()
        {
            if (!HasSeparateTriggerChannel || _triggerModel!.SocketConnectType == SocketConnectType.Server)
            {
                return;
            }

            lock (_triggerLock)
            {
                try
                {
                    _ = GetOrConnectTriggerSocketLocked();
                    if (_triggerFailureReported)
                    {
                        _triggerFailureReported = false;
                        AppLogger.Info($"扫码枪独立触发连接已恢复（{_triggerModel}）", "Scanner", category: LogCategory.Device);
                    }
                }
                catch (Exception ex)
                {
                    CloseTriggerSocketLocked();
                    if (!_triggerFailureReported)
                    {
                        _triggerFailureReported = true;
                        string reason = ex is SocketException socketEx
                            ? $"{socketEx.SocketErrorCode}（{ex.Message}）"
                            : ex.Message;
                        AppLogger.Warn(
                            $"扫码枪独立触发预连接失败（{_triggerModel}），将在触发时重连：{reason}",
                            "Scanner",
                            category: LogCategory.Device);
                    }
                }
            }
        }

        /// <summary>接受触发客户端接入（服务器角色）：登记到广播表并启动读循环判离线</summary>
        private void AcceptTriggerClients(Socket listener, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = listener.Accept();
                }
                catch (Exception)
                {
                    // 监听套接字被关闭（Stop/Dispose）或监听异常：退出循环
                    return;
                }

                string endpoint;
                try
                {
                    endpoint = client.RemoteEndPoint?.ToString() ?? "未知";
                }
                catch (Exception)
                {
                    endpoint = "未知";
                }

                lock (_triggerLock)
                {
                    // 与 Stop/Dispose 竞态：清理方先置空监听字段，此时接入的客户端直接丢弃
                    if (triggerListenSocket is null)
                    {
                        client.Dispose();
                        return;
                    }
                    triggerClients.Add(client);
                    _triggerFailureReported = false;
                }
                AppLogger.Info($"扫码枪独立触发服务端接入客户端 {endpoint}", "Scanner", category: LogCategory.Device);
                Task.Run(() => DrainTriggerClient(client, token), token);
            }
        }

        /// <summary>触发客户端读循环：仅负责发现对端关闭/异常并移出广播表</summary>
        private void DrainTriggerClient(Socket client, CancellationToken token)
        {
            byte[] buffer = new byte[1024];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (client.Receive(buffer) == 0)
                    {
                        break;
                    }
                }
            }
            catch (Exception)
            {
                // 断开/关闭：统一在 finally 移出广播表
            }
            finally
            {
                lock (_triggerLock)
                {
                    triggerClients.Remove(client);
                }
                try
                {
                    client.Dispose();
                }
                catch (Exception)
                {
                    // 释放失败忽略
                }
            }
        }

        /// <summary>取缓存的触发套接字，未连接时按配置端点新建 TCP 连接（调用方须持有 _triggerLock）</summary>
        private Socket GetOrConnectTriggerSocketLocked()
        {
            // Connected 是粘滞值：对端主动关闭后仍可能为 true，须再探测一次是否已断链
            if (triggerSocket is not null && triggerSocket.Connected && !IsPeerClosed(triggerSocket))
            {
                return triggerSocket;
            }

            CloseTriggerSocketLocked();

            if (!IPAddress.TryParse(_triggerModel!.IP, out IPAddress? address))
            {
                throw new SocketException((int)SocketError.AddressNotAvailable);
            }

            Socket socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                using CancellationTokenSource timeoutCts = new();
                if (ConnectTimeoutMs > 0)
                {
                    timeoutCts.CancelAfter(ConnectTimeoutMs);
                }
                socket.ConnectAsync(new IPEndPoint(address, _triggerModel.Port), timeoutCts.Token).GetAwaiter().GetResult();

                // ConnectAsync 完成不等于连接可用：实测存在任务先完成、握手尚未落定即发送报 NotConnected 的时隙；
                // 以可写探测兜底，等不到则按断链处理（由发送重试重建连接）
                if (!socket.Poll(TriggerConnectWritablePollUs, SelectMode.SelectWrite))
                {
                    throw new SocketException((int)SocketError.NotConnected);
                }

                EnableTcpKeepAlive(socket);
                triggerSocket = socket;
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>释放缓存的触发套接字（调用方须持有 _triggerLock）</summary>
        private void CloseTriggerSocketLocked()
        {
            Socket? socket = triggerSocket;
            triggerSocket = null;
            try
            {
                socket?.Dispose();
            }
            catch (Exception)
            {
                // 释放失败忽略
            }
        }

        /// <summary>关闭独立触发通道（Stop/Dispose 调用；未配置时无副作用）</summary>
        private void CloseTriggerChannel()
        {
            Socket? listenSocketToClose;
            Socket? clientSocketToClose;
            Socket[] clientsToClose;
            CancellationTokenSource? ctsToCancel;
            lock (_triggerLock)
            {
                listenSocketToClose = triggerListenSocket;
                triggerListenSocket = null;
                clientSocketToClose = triggerSocket;
                triggerSocket = null;
                clientsToClose = [.. triggerClients];
                triggerClients.Clear();
                ctsToCancel = _triggerServerCts;
                _triggerServerCts = null;
                _triggerFailureReported = false;
            }

            try
            {
                ctsToCancel?.Cancel();
            }
            catch (Exception)
            {
                // 取消失败忽略
            }
            try
            {
                listenSocketToClose?.Close();
            }
            catch (Exception)
            {
                // 关闭失败忽略
            }
            try
            {
                clientSocketToClose?.Dispose();
            }
            catch (Exception)
            {
                // 释放失败忽略
            }
            foreach (Socket client in clientsToClose)
            {
                try
                {
                    client.Dispose();
                }
                catch (Exception)
                {
                    // 释放失败忽略
                }
            }
            ctsToCancel?.Dispose();
        }
        #endregion

        #region 网口服务器
        private Socket? listenSocket;
        private readonly EthernetIPModel? EthernetServerModel;
        private bool EthernetServerConnectFlag = false;
        private readonly Dictionary<EthernetIPModel, Socket> OnLineList = [];
        private readonly Dictionary<EthernetIPModel, bool> BatchEthernetConnectFlag = [];
        // 在线表读写锁（Accept 线程 / 各 ReceiveMsg 线程 / Send 线程共享）与监听优雅取消令牌
        private readonly object _onlineLock = new();
        private CancellationTokenSource? _serverCts;

        /// <summary>
        /// 监听端口（服务器角色）：Accept 循环受取消令牌优雅退出；
        /// 在线表读写统一在 _onlineLock 下，重复连接同端点用索引器覆盖不再抛重复键。
        /// </summary>
        private void ListenConnection(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    Socket? clientSocket = listenSocket?.Accept();
                    if (clientSocket is null)
                    {
                        continue;
                    }

                    EthernetIPModel? ethernetIPModel = null;
                    try
                    {
                        if (clientSocket.RemoteEndPoint is IPEndPoint iPEndPoint)
                        {
                            ethernetIPModel = new(iPEndPoint.Address.ToString(), iPEndPoint.Port, SocketConnectType.Client);
                            lock (_onlineLock)
                            {
                                // 容忍同端点重连：索引器覆盖而非 Add 抛重复键
                                OnLineList[ethernetIPModel] = clientSocket;
                                BatchEthernetConnectFlag[ethernetIPModel] = true;
                                PruneOfflineClientsLocked();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn(string.Format(LanguageManager.Instance["LOG_ScanGunPortError"], ex.Message), category: LogCategory.Device);
                    }

                    EthernetIPModel? model = ethernetIPModel;
                    Task.Run(() => ReceiveMsg(clientSocket, model, token), token);
                }
            }
            catch (Exception ex)
            {
                // 主动 Stop/Dispose 关闭监听套接字会让 Accept 抛错，这属于正常退出，不上报错误
                if (token.IsCancellationRequested)
                {
                    EthernetServerConnectFlag = false;
                    return;
                }

                ErrorOccurred?.Invoke(this, new ScanErrorMessage
                {
                    OccurredTime = DateTime.Now,
                    ScannerType = ScannerType.EthernetServer,
                    Exception = ex,
                    Message = LanguageManager.Instance["LOG_ServerListenClose"]
                });
                EthernetServerConnectFlag = false;
                lock (_onlineLock)
                {
                    BatchEthernetConnectFlag.Clear();
                }
            }
        }

        /// <summary>在线表过大时清理已离线项（调用方须持有 _onlineLock）</summary>
        private void PruneOfflineClientsLocked()
        {
            if (BatchEthernetConnectFlag.Count <= 50)
            {
                return;
            }
            List<EthernetIPModel> offline = [];
            foreach (KeyValuePair<EthernetIPModel, bool> kv in BatchEthernetConnectFlag)
            {
                if (!kv.Value)
                {
                    offline.Add(kv.Key);
                }
            }
            foreach (EthernetIPModel key in offline)
            {
                BatchEthernetConnectFlag.Remove(key);
                OnLineList.Remove(key);
            }
        }

        /// <summary>把某在线客户端标记为离线并释放其套接字（锁内改表、锁外关连接）</summary>
        private void RemoveOnlineClient(EthernetIPModel? model)
        {
            if (model is null)
            {
                return;
            }
            Socket? socket = null;
            lock (_onlineLock)
            {
                if (OnLineList.TryGetValue(model, out socket))
                {
                    OnLineList.Remove(model);
                }
                if (BatchEthernetConnectFlag.ContainsKey(model))
                {
                    BatchEthernetConnectFlag[model] = false;
                }
            }
            try
            {
                socket?.Dispose();
            }
            catch (Exception)
            {
                // 释放失败忽略
            }
        }

        /// <summary>
        /// 接收方法（每客户端一线程）：使用独立的本地接收缓冲避免多客户端共享缓冲区互踩；
        /// 0 字节（对端正常关闭）与异常都判离线并退出，杜绝旧实现的 length==0 忙等。
        /// </summary>
        private void ReceiveMsg(Socket? clientSocket, EthernetIPModel? model, CancellationToken token)
        {
            int bufferSize = EthernetServerModel?.Buffersize ?? 2048;
            if (bufferSize <= 0)
            {
                bufferSize = 2048;
            }
            byte[] buffer = new byte[bufferSize];
            Encoding encoding = EthernetServerModel?.Encoding ?? Encoding.ASCII;

            while (!token.IsCancellationRequested)
            {
                int length;
                try
                {
                    length = clientSocket?.Receive(buffer) ?? 0;
                }
                catch (Exception ex)
                {
                    RemoveOnlineClient(model);
                    if (!token.IsCancellationRequested && model is not null)
                    {
                        ErrorOccurred?.Invoke(this, new ScanErrorMessage
                        {
                            OccurredTime = DateTime.Now,
                            ScannerType = ScannerType.EthernetServer,
                            Exception = ex,
                            Message = string.Format(LanguageManager.Instance["LOG_DisconnectInfo"], model)
                        });
                    }
                    return;
                }

                if (length == 0)
                {
                    // 对端优雅关闭
                    RemoveOnlineClient(model);
                    return;
                }

                try
                {
                    string ip = clientSocket?.RemoteEndPoint?.ToString() ?? string.Empty;
                    byte[] data = new byte[length];
                    Array.Copy(buffer, 0, data, 0, length);
                    StringBuilder stringBuilder = new();
                    foreach (byte b in data)
                    {
                        stringBuilder.Append(b.ToString("X2") + ' ');
                    }
                    string text = encoding.GetString(data);
                    ScanReceiveData scanReceiveData = new()
                    {
                        Data = text,
                        BytesData = data,
                        ASCIIStringData = text,
                        HEXStringData = stringBuilder.ToString(),
                        Result = text,
                        ScannerType = ScannerType.EthernetServer,
                        ReceiveTime = DateTime.Now,
                        ScannerID = ip
                    };
                    DataReceived?.Invoke(this, scanReceiveData);
                }
                catch (Exception ex)
                {
                    // 单帧处理失败不终止接收循环
                    AppLogger.Warn($"网口扫码服务器处理一帧数据失败：{ex.Message}", category: LogCategory.Device);
                }
            }
        }
        #endregion

        #endregion

        #region 公有

        #region 参数及事件
        /// <summary>
        /// 扫码枪接收数据事件委托
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        public delegate void ScannerDataReceived(object sender, ScanReceiveData e);
        /// <summary>
        /// 扫码枪接收数据事件
        /// </summary>
        public event ScannerDataReceived? DataReceived;

        /// <summary>
        /// 扫码枪发生错误事件委托
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        public delegate void ScannerError(object sender, ScanErrorMessage e);
        /// <summary>
        /// 扫码枪发生错误事件
        /// </summary>
        public event ScannerError? ErrorOccurred;

        /// <summary>
        /// 当前扫码枪类型
        /// </summary>
        public ScannerType ScannerType { get; } = ScannerType.InitScanner;

        /// <summary>
        /// 连接标识
        /// </summary>
        public bool IsConnect
        {
            get
            {
                bool result = false;
                switch (ScannerType)
                {
                    case ScannerType.InitScanner:
                        break;
                    case ScannerType.EthernetClient:
                        result = EthernetClientConnectFlag;
                        break;
                    case ScannerType.USB:
                        result = USBConnectFlag;
                        break;
                    case ScannerType.SerialPort:
                        result = SerialPortConnectFlag;
                        break;
                    case ScannerType.EthernetServer:
                        result = EthernetServerConnectFlag;
                        break;
                    default:
                        break;
                }
                return result;
            }
        }

        /// <summary>
        /// 服务器批量连接标识
        /// </summary>
        public Dictionary<EthernetIPModel, bool> IsBatchConnect
        {
            get
            {
                Dictionary<EthernetIPModel, bool> result = [];
                switch (ScannerType)
                {
                    case ScannerType.EthernetServer:
                        // 锁内快照，避免与 Accept/接收线程并发修改抛枚举异常（对外契约仍为 Dictionary）
                        lock (_onlineLock)
                        {
                            foreach (KeyValuePair<EthernetIPModel, bool> kv in BatchEthernetConnectFlag)
                            {
                                result[kv.Key] = kv.Value;
                            }
                        }
                        break;
                    default:
                        break;
                }
                return result;
            }
        }
        #endregion

        #region 构造函数
        /// <summary>
        /// USB扫码枪初始化（默认 Windows 低层键盘钩子旁路监听，不吞键）
        /// </summary>
        public ScanUtils()
            : this(new KeyboardWedgeHookListener())
        {
        }

        /// <summary>
        /// USB扫码枪初始化（注入自定义键盘仿真监听器；跨平台迁移时换 evdev 等实现）
        /// </summary>
        /// <param name="wedgeListener">键盘仿真监听器</param>
        public ScanUtils(IKeyboardWedgeListener wedgeListener)
        {
            ArgumentNullException.ThrowIfNull(wedgeListener);
            ScannerType = ScannerType.USB;
            _wedgeListener = wedgeListener;
            _wedgeListener.BarcodeReceived += OnWedgeBarcodeReceived;
            _wedgeListener.Failure += OnWedgeFailure;
        }

        /// <summary>
        /// 网口扫码枪初始化
        /// </summary>
        /// <param name="ethernetIPModel">网口参数</param>
        /// <param name="triggerConnection">独立触发连接端点（可空；非空时发送指令改走该 TCP 连接）</param>
        public ScanUtils(EthernetIPModel ethernetIPModel, EthernetIPModel? triggerConnection = null)
        {
            try
            {
                switch (ethernetIPModel.SocketConnectType)
                {
                    case SocketConnectType.Server:
                        // 主机作为服务器
                        ScannerType = ScannerType.EthernetServer;
                        EthernetServerModel = new EthernetIPModel(ethernetIPModel);
                        EthernetServerModel.Buffersize = EthernetServerModel.Buffersize == 2048 ? 1024 * 1024 * 2 : EthernetServerModel.Buffersize;
                        break;
                    case SocketConnectType.Client:
                        // 主机作为客户端
                        ScannerType = ScannerType.EthernetClient;
                        EthernetClientModel = new EthernetIPModel(ethernetIPModel);
                        break;
                    default:
                        break;
                }

                // 触发通道角色由配置决定：Client = 本机连接扫码枪触发端口；
                // Server = 本机监听触发端口、扫码枪接入后广播发送
                if (triggerConnection is not null
                    && (ScannerType == ScannerType.EthernetClient || ScannerType == ScannerType.EthernetServer))
                {
                    _triggerModel = new EthernetIPModel(triggerConnection);
                }
            }
            catch (Exception)
            {
                throw;
            }
        }

        /// <summary>
        /// 串口扫码枪初始化
        /// </summary>
        /// <param name="portName">端口名称</param>
        /// <param name="baudRate">波特率</param>
        /// <param name="dataBits">数据位</param>
        /// <param name="stopBits">停止位</param>
        /// <param name="parity">校验位</param>
        /// <param name="delayTime">读取延迟时间</param>
        public ScanUtils(string portName, int baudRate, int dataBits, StopBits stopBits, Parity parity, int delayTime = 50)
        {
            try
            {
                ScannerType = ScannerType.SerialPort;
                SerialPortDelayTime = delayTime;
                serialPort = new SerialPort
                {
                    PortName = portName,
                    BaudRate = baudRate,
                    DataBits = dataBits,
                    StopBits = stopBits,
                    Parity = parity
                };
                serialPort.DataReceived += SerialPort_DataReceived;
            }
            catch (Exception)
            {
                throw;
            }
        }

        #endregion

        #region 通用函数
        /// <summary>
        /// 开始接收扫码枪数据
        /// </summary>
        public void Start()
        {
            switch (ScannerType)
            {
                case ScannerType.InitScanner:
                    break;
                case ScannerType.EthernetClient:
                    // 统一走带超时的异步连接入口（同步阻塞等待，行为与原阻塞 Connect 一致，
                    // 但去掉了“5s 看门狗线程”竞态：不再在握手中途/收帧中途误杀 socket）
                    StartEthernetClientAsync(CancellationToken.None).GetAwaiter().GetResult();
                    break;
                case ScannerType.USB:
                    try
                    {
                        _wedgeListener?.Start();
                        USBConnectFlag = _wedgeListener?.IsRunning ?? false;
                        if (!USBConnectFlag)
                        {
                            throw new InvalidOperationException("USB 扫码枪监听器未能进入运行状态");
                        }
                    }
                    catch (Exception)
                    {
                        USBConnectFlag = false;
                        _wedgeListener?.Stop();
                        throw;
                    }
                    break;
                case ScannerType.SerialPort:
                    try
                    {
                        SerialPortOpen();
                        SerialPortConnectFlag = true;
                    }
                    catch (Exception)
                    {
                        SerialPortConnectFlag = false;
                        SerialPortClose();
                        throw;
                    }
                    break;
                case ScannerType.EthernetServer:
                    try
                    {
                        _serverCts?.Dispose();
                        _serverCts = new CancellationTokenSource();
                        listenSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                        IPEndPoint endPoint = new(IPAddress.Parse(EthernetServerModel?.IP ?? string.Empty), EthernetServerModel?.Port ?? -1);
                        listenSocket.Bind(endPoint);
                        listenSocket.Listen(10);
                        //开启一个线程监听（携带优雅取消令牌）
                        CancellationToken token = _serverCts.Token;
                        Task.Run(() => ListenConnection(token), token);
                        EthernetServerConnectFlag = true;
                    }
                    catch (Exception)
                    {
                        EthernetServerConnectFlag = false;
                        try
                        {
                            _serverCts?.Dispose();
                        }
                        catch (Exception)
                        {
                            // 释放失败忽略
                        }
                        _serverCts = null;
                        throw;
                    }
                    break;
                default:
                    break;
            }

            // 独立触发通道随接收链路一起建立：服务器角色开始监听，客户端角色预连长连接
            StartTriggerServer();
            StartTriggerClient();
        }

        /// <summary>客户端 TCP 连接超时（毫秒，默认 3s；&lt;=0 表示不设超时，仅靠系统 SYN 超时）</summary>
        public int ConnectTimeoutMs { get; set; } = 3000;

        /// <summary>
        /// 异步启动接收。网口客户端走带超时的真实连接（<see cref="Socket.ConnectAsync(EndPoint, CancellationToken)"/>），
        /// 连接失败/超时抛出交由上层判定为“连接失败”，不再把“Start 未抛异常”当成已连接；
        /// 其余类型（USB / 串口 / 网口服务器）沿用同步 <see cref="Start"/>（服务器在 Bind+Listen 成功后返回，失败抛出）。
        /// </summary>
        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            if (ScannerType == ScannerType.EthernetClient)
            {
                return StartEthernetClientAsync(cancellationToken);
            }

            Start();
            return Task.CompletedTask;
        }

        /// <summary>网口客户端真实连接：带超时的异步握手 → 启用链路保活 → 开始异步接收</summary>
        private async Task StartEthernetClientAsync(CancellationToken cancellationToken)
        {
            socketCore?.Close();

            // 触发长连接跟随接收连接生命周期：重建接收连接前先丢弃旧触发连接，
            // 接收连接成功后再预连（StartTriggerClient），避免沿用对端已关闭的旧连接
            lock (_triggerLock)
            {
                CloseTriggerSocketLocked();
            }

            if (!IPAddress.TryParse(EthernetClientModel.IP, out IPAddress? address))
            {
                throw new SocketException((int)SocketError.AddressNotAvailable);
            }

            Socket socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            EthernetClientConnectFlag = false;
            try
            {
                using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                if (ConnectTimeoutMs > 0)
                {
                    timeoutCts.CancelAfter(ConnectTimeoutMs);
                }

                // ConnectAsync 在超时/取消/主机不可达时抛异常 ⇒ 上层 OnConnectCoreAsync 判失败，纠正“ping 不通却连接成功”
                await socket.ConnectAsync(new IPEndPoint(address, EthernetClientModel.Port), timeoutCts.Token).ConfigureAwait(false);

                // 链路层保活：掉线无 FIN 也能在超时后让 EndReceive 抛错 → 翻连接标志并触发 ErrorOccurred
                EnableTcpKeepAlive(socket);

                socketCore = socket;
                EthernetClientConnectFlag = true;
                socket.BeginReceive(EthernetClientModel.Buffer, 0, EthernetClientModel.Buffersize, SocketFlags.None, new AsyncCallback(ReceiveCallBack), socket);
                StartTriggerServer();
                StartTriggerClient();
            }
            catch
            {
                EthernetClientConnectFlag = false;
                try
                {
                    socket.Dispose();
                }
                catch (Exception)
                {
                    // 释放失败忽略
                }
                throw;
            }
        }

        /// <summary>启用 TCP 链路层保活（Windows 自定义参数：空闲 2s 起、每 1s 探测；不支持时退化默认保活开关）</summary>
        private static void EnableTcpKeepAlive(Socket socket)
        {
            try
            {
                byte[] values = new byte[12];
                BitConverter.GetBytes((uint)1).CopyTo(values, 0);      // onoff = 1
                BitConverter.GetBytes((uint)2000).CopyTo(values, 4);   // 空闲时间 ms
                BitConverter.GetBytes((uint)1000).CopyTo(values, 8);   // 探测间隔 ms
                socket.IOControl(IOControlCode.KeepAliveValues, values, null);
            }
            catch (Exception)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                }
                catch (Exception)
                {
                    // 平台不支持则忽略，仍靠收帧异常判死
                }
            }
        }

        /// <summary>
        /// 停止接收扫码枪数据
        /// </summary>
        public void Stop()
        {
            try
            {
                CloseTriggerChannel();

                switch (ScannerType)
                {
                    case ScannerType.InitScanner:
                        break;
                    case ScannerType.EthernetClient:
                        if (EthernetClientConnectFlag)
                        {
                            EthernetClientConnectFlag = false;
                            socketCore?.Close();
                        }
                        break;
                    case ScannerType.USB:
                        if (USBConnectFlag)
                        {
                            USBConnectFlag = false;
                            _wedgeListener?.Stop();
                        }
                        break;
                    case ScannerType.SerialPort:
                        if (SerialPortConnectFlag)
                        {
                            SerialPortConnectFlag = false;
                            SerialPortClose();
                        }
                        break;
                    case ScannerType.EthernetServer:
                        if (EthernetServerConnectFlag)
                        {
                            EthernetServerConnectFlag = false;
                            try
                            {
                                _serverCts?.Cancel();
                            }
                            catch (Exception)
                            {
                                // 取消失败忽略
                            }

                            listenSocket?.Close();

                            Socket[] clients;
                            lock (_onlineLock)
                            {
                                clients = [.. OnLineList.Values];
                                OnLineList.Clear();
                                BatchEthernetConnectFlag.Clear();
                            }
                            foreach (Socket client in clients)
                            {
                                try
                                {
                                    client?.Close();
                                }
                                catch (Exception)
                                {
                                    // 关闭失败忽略
                                }
                            }

                            try
                            {
                                _serverCts?.Dispose();
                            }
                            catch (Exception)
                            {
                                // 释放失败忽略
                            }
                            _serverCts = null;
                        }
                        break;
                    default:
                        break;
                }
            }
            catch (Exception)
            {
                throw;
            }

        }

        /// <summary>
        /// 重启接收
        /// </summary>
        public void Restart()
        {
            try
            {
                Stop();
                Start();
            }
            catch (Exception)
            {
                throw;
            }
        }

        /// <summary>
        /// 释放所有使用的资源
        /// </summary>
        public void Dispose()
        {
            try
            {
                Stop();
            }
            catch (Exception)
            {

            }
            finally
            {
                // 确保资源释放成功
                socketCore?.Dispose();
                serialPort?.Dispose();
                listenSocket?.Dispose();
                if (ScannerType == ScannerType.USB)
                {
                    _wedgeListener?.Dispose();
                }
            }
        }

        #region 发送信息
        /// <summary>
        /// 向服务器在线客户端发送：锁内快照在线表、锁外逐台发送（target 为空=广播）。
        /// 单台失败仅记日志不中断其余（避免旧的无锁枚举竞态与一错全断）。
        /// </summary>
        private void SendToServerClients(byte[] bytes, EthernetIPModel? target)
        {
            KeyValuePair<EthernetIPModel, Socket>[] snapshot;
            lock (_onlineLock)
            {
                snapshot = [.. OnLineList];
            }
            foreach (KeyValuePair<EthernetIPModel, Socket> item in snapshot)
            {
                if (target is not null && !string.Equals(item.Key.IP, target.IP, StringComparison.Ordinal))
                {
                    continue;
                }
                try
                {
                    item.Value.Send(bytes);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"网口扫码服务器向 {item.Key} 发送失败：{ex.Message}", category: LogCategory.Device);
                }
            }
        }

        /// <summary>
        /// 发送信号(字符串)
        /// </summary>
        /// <param name="msg">发送消息</param>
        /// <param name="ethernetClientIP">要发送到的客户端IP,Port不识别</param>
        public void Send(string msg, EthernetIPModel? ethernetClientIP = null)
        {
            switch (ScannerType)
            {
                case ScannerType.InitScanner:
                    break;
                case ScannerType.EthernetClient:
                    if (TrySendViaTriggerChannel(EthernetClientModel.Encoding.GetBytes(msg)))
                    {
                        break;
                    }
                    if (EthernetClientConnectFlag)
                    {
                        try
                        {
                            byte[] bytStr = EthernetClientModel.Encoding.GetBytes(msg);
                            socketCore?.BeginSend(bytStr, 0, bytStr.Length, SocketFlags.None, new AsyncCallback((iar) =>
                            {
                                Socket? Skt = (iar.AsyncState as Socket);
                                int length = socketCore.EndSend(iar);
                            }), socketCore);
                        }
                        catch (SocketException)
                        {
                            EthernetClientConnectFlag = false;
                            throw;
                        }
                        catch (Exception)
                        {
                            throw;
                        }
                    }
                    break;
                case ScannerType.USB:
                    break;
                case ScannerType.SerialPort:
                    if (SerialPortConnectFlag)
                    {
                        try
                        {
                            serialPort?.Write(msg);
                        }
                        catch (Exception)
                        {
                            throw;
                        }
                    }
                    break;
                case ScannerType.EthernetServer:
                    if (TrySendViaTriggerChannel(EthernetServerModel?.Encoding.GetBytes(msg) ?? []))
                    {
                        break;
                    }
                    if (EthernetServerConnectFlag)
                    {
                        SendToServerClients(EthernetServerModel?.Encoding.GetBytes(msg) ?? [], ethernetClientIP);
                    }
                    break;
                default:
                    break;
            }
        }

        /// <summary>
        /// 发送信号(字节数组)
        /// </summary>
        /// <param name="msg">发送消息</param>
        /// <param name="ethernetClientIP">要发送到的客户端IP,Port不识别</param>
        public void Send(byte[] msg, EthernetIPModel? ethernetClientIP = null)
        {
            switch (ScannerType)
            {
                case ScannerType.InitScanner:
                    break;
                case ScannerType.EthernetClient:
                    if (TrySendViaTriggerChannel(msg))
                    {
                        break;
                    }
                    if (EthernetClientConnectFlag)
                    {
                        try
                        {
                            byte[] bytStr = msg;
                            socketCore?.BeginSend(bytStr, 0, bytStr.Length, SocketFlags.None, new AsyncCallback((iar) =>
                            {
                                Socket? Skt = (iar.AsyncState as Socket);
                                int length = socketCore.EndSend(iar);
                            }), socketCore);
                        }
                        catch (SocketException)
                        {
                            EthernetClientConnectFlag = false;
                            throw;
                        }
                        catch (Exception)
                        {
                            throw;
                        }
                    }
                    break;
                case ScannerType.USB:
                    break;
                case ScannerType.SerialPort:
                    if (SerialPortConnectFlag)
                    {
                        try
                        {
                            serialPort?.Write(msg, 0, msg.Length);
                        }
                        catch (Exception)
                        {
                            throw;
                        }
                    }
                    break;
                case ScannerType.EthernetServer:
                    if (TrySendViaTriggerChannel(msg))
                    {
                        break;
                    }
                    if (EthernetServerConnectFlag)
                    {
                        SendToServerClients(msg, ethernetClientIP);
                    }
                    break;
                default:
                    break;
            }
        }

        /// <summary>
        /// 发送16进制信号(字符串)
        /// </summary>
        /// <param name="msg">发送消息</param>
        /// <param name="ethernetClientIP">要发送到的客户端IP,Port不识别</param>
        public void SendHEX(string msg, EthernetIPModel? ethernetClientIP = null)
        {
            try
            {
                string pattern = @"\s";
                string replacement = "";
                Regex rgx = new(pattern);
                string send_data = rgx.Replace(msg, replacement);
                // 奇数发送处理
                if (send_data.Length % 2 != 0)
                {
                    send_data = $"0{send_data}";
                }
                int num = (send_data.Length - send_data.Length % 2) / 2;
                byte[] send_buf = new byte[num];
                for (int i = 0; i < num; i++)
                {
                    send_buf[i] = Convert.ToByte(send_data.Substring(i * 2, 2), 16);
                }

                switch (ScannerType)
                {
                    case ScannerType.InitScanner:
                        break;
                    case ScannerType.EthernetClient:
                        if (TrySendViaTriggerChannel(send_buf))
                        {
                            break;
                        }
                        if (EthernetClientConnectFlag)
                        {
                            try
                            {
                                byte[] bytStr = send_buf;
                                socketCore?.BeginSend(bytStr, 0, bytStr.Length, SocketFlags.None, new AsyncCallback((iar) =>
                                {
                                    Socket? Skt = (iar.AsyncState as Socket);
                                    int length = socketCore.EndSend(iar);
                                }), socketCore);
                            }
                            catch (SocketException)
                            {
                                EthernetClientConnectFlag = false;
                                throw;
                            }
                            catch (Exception)
                            {
                                throw;
                            }
                        }
                        break;
                    case ScannerType.USB:
                        break;
                    case ScannerType.SerialPort:
                        if (SerialPortConnectFlag)
                        {
                            try
                            {
                                serialPort?.Write(send_buf, 0, send_buf.Length);
                            }
                            catch (Exception)
                            {
                                throw;
                            }
                        }
                        break;
                    case ScannerType.EthernetServer:
                        if (TrySendViaTriggerChannel(send_buf))
                        {
                            break;
                        }
                        if (EthernetServerConnectFlag)
                        {
                            SendToServerClients(send_buf, ethernetClientIP);
                        }
                        break;
                    default:
                        break;
                }
            }
            catch (Exception)
            {
                throw;
            }
        }

        #endregion

        #endregion

        #endregion

    }

    public enum ScannerType
    {
        InitScanner = 0,
        EthernetClient = 1,
        USB = 2,
        SerialPort = 3,
        EthernetServer = 4
    }

    public enum SocketConnectType
    {
        Server = 0,
        Client = 1
    }

    public class ScanReceiveData
    {
        public DateTime ReceiveTime = DateTime.Now;

        public ScannerType ScannerType = ScannerType.InitScanner;

        public string ScannerID = string.Empty;

        public object Data = string.Empty;

        public string HEXStringData = string.Empty;

        public string ASCIIStringData = string.Empty;

        public byte[] BytesData = [];

        public string Result = string.Empty;

    }

    public class ScanErrorMessage
    {
        public DateTime OccurredTime = DateTime.Now;

        public ScannerType ScannerType = ScannerType.InitScanner;

        public string Message = string.Empty;

        public Exception Exception = new();
    }

    public class EthernetIPModel
    {
        private SocketConnectType socketConnectType;
        private Encoding encoding;
        private int buffersize;
        private string ip;
        private int port;
        private byte[] buffer;

        public SocketConnectType SocketConnectType { get => socketConnectType; set => socketConnectType = value; }
        public Encoding Encoding { get => encoding; set => encoding = value; }
        public int Buffersize { get => buffersize; set { buffer = new byte[value]; buffersize = value; } }
        public string IP { get => ip; set => ip = value; }
        public int Port { get => port; set => port = value; }
        public byte[] Buffer { get => buffer; }

        /// <summary>
        /// 初始化以太网类
        /// </summary>
        /// <param name="ip">IP地址</param>
        /// <param name="port">端口号</param>
        /// <param name="socketConnectType">连接类型</param>
        /// <param name="encoding">解析编码(默认为ASCII)</param>
        public EthernetIPModel(string ip, int port, SocketConnectType socketConnectType, int buffersize = 2048, Encoding? encoding = null)
        {
            this.ip = ip.Trim();
            this.port = port;
            this.socketConnectType = socketConnectType;
            this.encoding = encoding ?? Encoding.ASCII;
            this.buffersize = buffersize;
            buffer = new byte[buffersize];
        }

        public EthernetIPModel(EthernetIPModel OldEthernetIPModel)
        {
            ip = OldEthernetIPModel.IP;
            port = OldEthernetIPModel.Port;
            socketConnectType = OldEthernetIPModel.SocketConnectType;
            encoding = OldEthernetIPModel.Encoding ?? Encoding.ASCII;
            buffersize = OldEthernetIPModel.Buffersize;
            buffer = new byte[OldEthernetIPModel.Buffersize];
        }

        public override string ToString()
        {
            return $"{IP}:{Port}";
        }

        public override bool Equals(object? obj)
        {
            return obj is EthernetIPModel model &&
                   SocketConnectType == model.SocketConnectType &&
                   EqualityComparer<Encoding>.Default.Equals(Encoding, model.Encoding) &&
                   Buffersize == model.Buffersize &&
                   IP == model.IP &&
                   Port == model.Port;
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(SocketConnectType, Encoding, Buffersize, IP, Port);
        }
    }
}
