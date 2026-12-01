#if BRANCH_FULL || BRANCH_MOTOR
// ============================================================================
//  文件：AndroidDeviceFunctionViewModel.cs
//  说明：Android 设备简单 ADB 命令页。只向当前卡片对应的 IAndroidDevice 下发参数；
//        设备实现负责添加 -s SerialNumber、命令串行化和节拍限制，本页不启动 ADB 进程。
// ============================================================================

using System.ComponentModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Android;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Device;

/// <summary>Android 设备 ADB 命令收发页（随设备功能窗口创建和释放）。</summary>
public sealed class AndroidDeviceFunctionViewModel : ViewModelBase, IDisposable
{
    private readonly IAndroidDevice _device;
    private readonly AndroidBoardCommandGate? _boardCommandGate;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _operationLock = new();
    private CancellationTokenSource? _activeOperation;
    private string _argumentsText = "shell \"getprop ro.product.model\"";
    private string _standardOutput = string.Empty;
    private string _standardError = string.Empty;
    private string? _statusKey = "ADB_StatusReady";
    private string _statusDetail = string.Empty;
    private bool _isBusy;
    private bool _disposed;

    /// <summary>绑定到设备卡片传入的具体 Android 设备，不查找或选择其他设备。</summary>
    public AndroidDeviceFunctionViewModel(IAndroidDevice device, AndroidBoardCommandGate? boardCommandGate = null)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _boardCommandGate = boardCommandGate;
        CommandKinds =
        [
            new AndroidCommandKindOption(AndroidCommandKind.Read, "ADB_KindRead"),
            new AndroidCommandKindOption(AndroidCommandKind.Write, "ADB_KindWrite"),
            new AndroidCommandKindOption(AndroidCommandKind.Special, "ADB_KindSpecial"),
        ];
        SelectedCommandKind = CommandKinds[0];

        IObservable<bool> canSend = this.WhenAnyValue(
            x => x.CanEditCommand,
            x => x.ArgumentsText,
            (canEdit, arguments) => canEdit && !string.IsNullOrWhiteSpace(arguments));
        SendCommand = ReactiveCommand.CreateFromTask(SendAsync, canSend);
        CancelCommand = ReactiveCommand.Create(Cancel, this.WhenAnyValue(x => x.IsBusy));
        ClearCommand = ReactiveCommand.Create(Clear);

        _device.StateChanged += OnStateChanged;
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        RefreshConnectionStatus();
    }

    public string DeviceName => _device.Name;

    public string SerialNumber => _device.SerialNumber;

    public string SerialNumberDisplayText => string.Format(LanguageManager.Instance["ADB_SerialNumber"], SerialNumber);

    public HardwareConnectionState State => _device.State;

    public bool IsConnected => _device.State == HardwareConnectionState.Connected;

    public IReadOnlyList<AndroidCommandKindOption> CommandKinds { get; }

    public AndroidCommandKindOption SelectedCommandKind
    {
        get => field;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>完整 ADB 参数，不含 adb、-s 或序列号；带空格的 shell 载荷请用双引号。</summary>
    public string ArgumentsText
    {
        get => _argumentsText;
        set => this.RaiseAndSetIfChanged(ref _argumentsText, value ?? string.Empty);
    }

    /// <summary>设备返回的标准输出，保留原始文本。</summary>
    public string StandardOutput
    {
        get => _standardOutput;
        private set => this.RaiseAndSetIfChanged(ref _standardOutput, value);
    }

    /// <summary>命令失败时的标准错误；非零退出时同时保留标准输出。</summary>
    public string StandardError
    {
        get => _standardError;
        private set => this.RaiseAndSetIfChanged(ref _standardError, value);
    }

    public string StatusText => _statusKey is null
        ? _statusDetail
        : LanguageManager.Instance[_statusKey];

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_isBusy == value) return;
            this.RaiseAndSetIfChanged(ref _isBusy, value);
            this.RaisePropertyChanged(nameof(CanEditCommand));
        }
    }

    public bool CanEditCommand => !_disposed && IsConnected && !IsBusy;

    public ReactiveCommand<RxVoid, RxVoid> SendCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CancelCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ClearCommand { get; }

    private async Task SendAsync()
    {
        IReadOnlyList<string> arguments;
        try
        {
            arguments = ParseArguments(ArgumentsText);
        }
        catch (ArgumentException)
        {
            SetStatusKey("ADB_StatusArgError");
            return;
        }

        CancellationTokenSource? operation;
        bool boardGateEntered = false;
        lock (_operationLock)
        {
            if (_disposed || _isBusy || !IsConnected) return;
            if (_boardCommandGate is { } gate && !gate.TryEnter())
            {
                StandardOutput = string.Empty;
                StandardError = LanguageManager.Instance["ADB_BoardBusy"];
                SetStatusKey("ADB_StatusBlockedBoardBusy");
                return;
            }

            boardGateEntered = _boardCommandGate is not null;
            operation = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            _activeOperation = operation;
            IsBusy = true;
        }

        StandardOutput = string.Empty;
        StandardError = string.Empty;
        SetStatusKey("ADB_StatusExecuting");

        try
        {
            // 必须经设备接口执行；实现会添加当前 SerialNumber，禁止在此拼 -s 或直接启动 adb。
            string output = await _device.ExecuteAdbAsync(
                arguments,
                SelectedCommandKind.Kind,
                operation.Token).ConfigureAwait(true);
            StandardOutput = output;
            SetStatusKey("ADB_StatusSuccess");
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            SetStatusDetail(_disposed ? string.Empty : LanguageManager.Instance["ADB_StatusCancelled"]);
        }
        catch (AdbCommandException ex)
        {
            StandardOutput = ex.StandardOutput;
            StandardError = ex.StandardError;
            SetStatusDetail(string.Format(
                LanguageManager.Instance["ADB_StatusFailedCode"],
                ex.ExitCode,
                ex.Message));
        }
        catch (Exception ex)
        {
            StandardError = ex.Message;
            SetStatusDetail(string.Format(LanguageManager.Instance["ADB_StatusFailed"], ex.Message));
        }
        finally
        {
            if (boardGateEntered)
            {
                _boardCommandGate!.Release();
            }
            lock (_operationLock)
            {
                if (ReferenceEquals(_activeOperation, operation))
                {
                    _activeOperation = null;
                    IsBusy = false;
                }
            }
            operation.Dispose();
        }
    }

    private void Cancel()
    {
        lock (_operationLock)
        {
            _activeOperation?.Cancel();
            if (!_disposed) SetStatusKey("ADB_StatusCancelling");
        }
    }

    private void Clear()
    {
        StandardOutput = string.Empty;
        StandardError = string.Empty;
        SetStatusKey("ADB_StatusReady");
    }

    private void OnStateChanged(object? sender, HardwareStateChangedEventArgs e)
        => ExecuteOnUIThread(RefreshConnectionStatus);

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != "item[]") return;
        foreach (AndroidCommandKindOption option in CommandKinds)
        {
            option.RaiseDisplayNameChanged();
        }
        this.RaisePropertyChanged(nameof(SerialNumberDisplayText));
        this.RaisePropertyChanged(nameof(StatusText));
    }

    private void RefreshConnectionStatus()
    {
        if (_disposed) return;
        this.RaisePropertyChanged(nameof(State));
        this.RaisePropertyChanged(nameof(IsConnected));
        this.RaisePropertyChanged(nameof(CanEditCommand));
        if (!IsBusy)
        {
            SetStatusKey(IsConnected ? "ADB_StatusReady" : "ADB_StatusNotConnected");
        }
    }

    private void SetStatusKey(string key)
    {
        _statusKey = key;
        _statusDetail = string.Empty;
        this.RaisePropertyChanged(nameof(StatusText));
    }

    private void SetStatusDetail(string detail)
    {
        _statusKey = null;
        _statusDetail = detail;
        this.RaisePropertyChanged(nameof(StatusText));
    }

    /// <summary>解析主机侧参数字符串；双引号可把含空格的 shell 载荷保留为单个参数。</summary>
    internal static IReadOnlyList<string> ParseArguments(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException(LanguageManager.Instance["ADB_ArgsEmpty"]);
        }

        List<string> arguments = [];
        System.Text.StringBuilder current = new();
        bool quoted = false;
        bool hasToken = false;

        foreach (char c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (hasToken)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }

        if (quoted) throw new ArgumentException(LanguageManager.Instance["ADB_UnclosedQuote"]);
        if (hasToken) arguments.Add(current.ToString());
        if (arguments.Count == 0) throw new ArgumentException(LanguageManager.Instance["ADB_ArgsEmpty"]);
        if (arguments.Any(string.IsNullOrEmpty)) throw new ArgumentException(LanguageManager.Instance["ADB_EmptyArgument"]);
        if (arguments[0].StartsWith("-s", StringComparison.Ordinal))
        {
            throw new ArgumentException(LanguageManager.Instance["ADB_NoSerialArgument"]);
        }
        return arguments;
    }

    public void Dispose()
    {
        lock (_operationLock)
        {
            if (_disposed) return;
            _disposed = true;
            _disposeCts.Cancel();
            _activeOperation?.Cancel();
            _disposeCts.Dispose();
            IsBusy = false;
        }
        _device.StateChanged -= OnStateChanged;
        LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
        ExecuteOnUIThread(() => this.RaisePropertyChanged(nameof(CanEditCommand)));
    }
}

/// <summary>命令类型下拉项，直接携带设备接口要求的节拍语义。</summary>
public sealed class AndroidCommandKindOption(AndroidCommandKind kind, string labelKey) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public AndroidCommandKind Kind { get; } = kind;

    public string LabelKey { get; } = labelKey;

    public string DisplayName => LanguageManager.Instance[LabelKey];

    public void RaiseDisplayNameChanged()
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
}
#endif
