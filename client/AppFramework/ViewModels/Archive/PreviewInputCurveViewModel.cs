using System.Globalization;
using System.IO;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Shared;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 测试预览页的输入曲线行：模块声明的每个数据源键一行
    /// （扭力档案 Go/Back/Total，虚位档案多一个 Go2）。
    /// 只负责「导入 / 清除一条曲线」，曲线变化后经构造注入的回调通知预览 VM 自动重跑；
    /// 曲线仅存内存、不落盘，也不回写档案。
    /// </summary>
    public sealed class PreviewInputCurveViewModel : ViewModelBase
    {
        /// <summary>曲线文件选择过滤器（与工具参数里的曲线文件参数同一口径；*.txt 覆盖老 Excel 另存的制表符分隔文本）</summary>
        private const string CurveFileFilter = "曲线文件 (*.csv;*.txt)|*.csv;*.txt|所有文件 (*.*)|*.*";

        /// <summary>曲线变化回调（预览 VM 据此防抖重跑）</summary>
        private readonly Action _changed;

        /// <summary>曲线显隐回调（只重绘图表，不重跑执行）</summary>
        private readonly Action _visibilityChanged;

        private CurveData? _curve;
        private string _fileName = string.Empty;
        private string _errorText = string.Empty;
        private bool _isVisible = true;

        /// <summary>
        /// 按模块声明的数据源键创建一行。
        /// </summary>
        /// <param name="key">数据源键（写入引擎输入曲线字典的键）</param>
        /// <param name="display">本地化显示名</param>
        /// <param name="colorHex">模块声明的曲线颜色（#RRGGBB；空=控件默认色）</param>
        /// <param name="changed">曲线导入/清除后的通知回调</param>
        /// <param name="visibilityChanged">曲线显隐切换后的通知回调</param>
        public PreviewInputCurveViewModel(string key, string display, string colorHex, Action changed, Action visibilityChanged)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Display = string.IsNullOrEmpty(display) ? key : display;
            ColorHex = colorHex ?? string.Empty;
            _changed = changed ?? throw new ArgumentNullException(nameof(changed));
            _visibilityChanged = visibilityChanged ?? throw new ArgumentNullException(nameof(visibilityChanged));

            ImportCommand = ReactiveCommand.Create(Import);
            ClearCommand = ReactiveCommand.Create(Clear);
        }

        /// <summary>数据源键</summary>
        public string Key { get; }

        /// <summary>本地化显示名</summary>
        public string Display { get; }

        /// <summary>图表曲线颜色（#RRGGBB；空串=走控件默认色）</summary>
        public string ColorHex { get; }

        /// <summary>已导入曲线（未导入为 null）</summary>
        public CurveData? Curve => _curve;

        /// <summary>是否已导入有效曲线</summary>
        public bool HasCurve => _curve is { Count: > 0 };

        /// <summary>导入文件名（未导入为空串）</summary>
        public string FileName => _fileName;

        /// <summary>点数说明（未导入显示「未导入曲线」）</summary>
        public string StatusText => HasCurve
            ? string.Format(CultureInfo.CurrentCulture,
                LanguageManager.Instance["PRV_PointCountFormat"],
                _curve!.Count.ToString(CultureInfo.CurrentCulture))
            : LanguageManager.Instance["PRV_NoCurveLoaded"];

        /// <summary>是否在图表中显示本曲线（只影响显示，隐藏后仍参与执行）</summary>
        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value)
                {
                    return;
                }

                _isVisible = value;
                this.RaisePropertyChanged();
                _visibilityChanged();
            }
        }

        /// <summary>导入失败原因（空串=无错误）</summary>
        public string ErrorText => _errorText;

        /// <summary>存在导入错误</summary>
        public bool HasError => _errorText.Length > 0;

        /// <summary>导入曲线（CSV）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ImportCommand { get; }

        /// <summary>清除已导入曲线</summary>
        public ReactiveCommand<RxVoid, RxVoid> ClearCommand { get; }

        private void Import()
        {
            Microsoft.Win32.OpenFileDialog dialog = new()
            {
                Filter = CurveFileFilter,
                Title = string.Format(CultureInfo.CurrentCulture,
                    LanguageManager.Instance["PRV_ImportCurveTitle"], Display)
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            if (!CurveFileIO.TryReadCurve(dialog.FileName, out CurveData? curve, out string? error) || curve is null)
            {
                _errorText = string.IsNullOrEmpty(error)
                    ? LanguageManager.Instance["PRV_CurveImportFailed"]
                    : error;
                RaiseRowChanged();
                return;
            }

            _curve = curve;
            _fileName = Path.GetFileName(dialog.FileName);
            _errorText = string.Empty;
            // 重新导入后恢复显示，避免上一份"隐藏"状态让新曲线看不见
            _isVisible = true;
            RaiseRowChanged();
            this.RaisePropertyChanged(nameof(IsVisible));
            _changed();
        }

        private void Clear()
        {
            if (_curve is null && _fileName.Length == 0 && _errorText.Length == 0)
            {
                return;
            }

            _curve = null;
            _fileName = string.Empty;
            _errorText = string.Empty;
            RaiseRowChanged();
            _changed();
        }

        /// <summary>刷新本行显示字段（曲线/文件名/状态/错误一次性通知）</summary>
        private void RaiseRowChanged()
        {
            this.RaisePropertyChanged(nameof(Curve));
            this.RaisePropertyChanged(nameof(HasCurve));
            this.RaisePropertyChanged(nameof(FileName));
            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(ErrorText));
            this.RaisePropertyChanged(nameof(HasError));
        }
    }
}
