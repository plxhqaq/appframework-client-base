// ============================================================================
//  文件：ScanDeviceWindowViewModel.cs
//  说明：扫码枪通用功能页内容 VM。解析目标设备为 IScanClient，订阅 DataReceived
//        （IO 线程触发 → 切 UI 线程），保留最新条码 + 环形历史（上限 50，带时间戳），
//        提供「复制」到剪贴板。窗口关闭时由外壳 Dispose：退订事件。
// ============================================================================

using System.Collections.ObjectModel;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Scan.Abstractions;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.Scan.UI.ViewModels;

/// <summary>
/// 扫码枪功能页内容 ViewModel（每设备一实例，随窗口打开创建、关闭释放）。
/// </summary>
public sealed class ScanDeviceWindowViewModel : ViewModelBase, IDisposable
{
    /// <summary>历史保留条数上限（超出移除最旧）</summary>
    private const int MaxHistory = 50;

    private readonly IScanClient _client;
    private bool _disposed;

    private string _latestBarcode = string.Empty;

    /// <param name="client">目标扫码枪设备</param>
    public ScanDeviceWindowViewModel(IScanClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _client.DataReceived += OnDataReceived;

        CopyLatestCommand = ReactiveCommand.Create(CopyLatest);
        CopyItemCommand = ReactiveCommand.Create<ScanBarcodeItemViewModel>(CopyItem);
        ClearCommand = ReactiveCommand.Create(ClearHistory);
    }

    /// <summary>设备实例名（页头显示）</summary>
    public string DeviceName => _client.Name;

    /// <summary>最新一条条码（无则空）</summary>
    public string LatestBarcode
    {
        get => _latestBarcode;
        private set => this.RaiseAndSetIfChanged(ref _latestBarcode, value);
    }

    /// <summary>是否已有条码（控制复制按钮/占位显示）</summary>
    public bool HasBarcode => !string.IsNullOrEmpty(LatestBarcode);

    /// <summary>条码历史（最新在前，最多 <see cref="MaxHistory"/> 条）</summary>
    public ObservableCollection<ScanBarcodeItemViewModel> History { get; } = [];

    /// <summary>复制最新条码</summary>
    public ReactiveCommand<RxVoid, RxVoid> CopyLatestCommand { get; }

    /// <summary>复制指定历史条目</summary>
    public ReactiveCommand<ScanBarcodeItemViewModel, RxVoid> CopyItemCommand { get; }

    /// <summary>清空历史</summary>
    public ReactiveCommand<RxVoid, RxVoid> ClearCommand { get; }

    private void OnDataReceived(object? sender, ScanDataReceivedEventArgs e)
    {
        // IO 线程触发，切回 UI 线程更新绑定集合
        ExecuteOnUIThread(() => Append(e.Barcode));
    }

    private void Append(string barcode)
    {
        if (string.IsNullOrEmpty(barcode))
        {
            return;
        }

        LatestBarcode = barcode;
        this.RaisePropertyChanged(nameof(HasBarcode));

        History.Insert(0, new ScanBarcodeItemViewModel(barcode, DateTimeOffset.Now));
        while (History.Count > MaxHistory)
        {
            History.RemoveAt(History.Count - 1);
        }
    }

    private void CopyLatest()
    {
        if (!string.IsNullOrEmpty(LatestBarcode))
        {
            TrySetClipboard(LatestBarcode);
        }
    }

    private void CopyItem(ScanBarcodeItemViewModel? item)
    {
        if (item is not null)
        {
            TrySetClipboard(item.Barcode);
        }
    }

    private void ClearHistory()
    {
        History.Clear();
    }

    private static void TrySetClipboard(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
        }
        catch
        {
            // 剪贴板被占用时忽略（不弹错误框打断观察）
        }
    }

    /// <summary>释放：退订设备事件（外壳窗口关闭时调用）</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.DataReceived -= OnDataReceived;
    }
}

/// <summary>单条条码历史项（条码 + 接收时间）。</summary>
public sealed class ScanBarcodeItemViewModel
{
    public ScanBarcodeItemViewModel(string barcode, DateTimeOffset receivedAt)
    {
        Barcode = barcode;
        TimeText = receivedAt.ToString("HH:mm:ss");
    }

    /// <summary>条码内容</summary>
    public string Barcode { get; }

    /// <summary>接收时间（HH:mm:ss）</summary>
    public string TimeText { get; }
}
