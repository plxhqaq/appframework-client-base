using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Input;
using AppFramework.UI.Controls;
using ReactiveUI;

namespace AppFramework.View.Samples
{
    /// <summary>UI 组合组件样例页（仅 Debug 构建注册菜单），用于浏览器/人工验收组件规范。</summary>
    public partial class UiComponentSampleView : System.Windows.Controls.UserControl, INotifyPropertyChanged
    {
        private string? _scanText;
        private string? _scanStatus;
        private SaveButtonState _saveState = SaveButtonState.Default;

        public UiComponentSampleView()
        {
            InitializeComponent();
            DataContext = this;

            ScanSubmitCommand = ReactiveCommand.Create(() =>
            {
                ScanStatus = string.IsNullOrWhiteSpace(ScanText)
                    ? "请输入条码后再提交"
                    : $"已提交：{ScanText}";
            });
            ScanClearCommand = ReactiveCommand.Create(() =>
            {
                ScanText = null;
                ScanStatus = null;
            });
            DangerCommand = ReactiveCommand.Create(() => ScanStatus = "危险操作示例：删除设备（未真正执行）");
            ResetCommand = ReactiveCommand.Create(() => ScanStatus = "已重置为默认值（样例）");
            SaveCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                SaveState = SaveButtonState.Saving;
                await Task.Delay(600);
                SaveState = SaveButtonState.Success;
                ScanStatus = "保存成功（样例）";
            });
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public ICommand ScanSubmitCommand { get; }

        public ICommand ScanClearCommand { get; }

        public ICommand DangerCommand { get; }

        public ICommand ResetCommand { get; }

        public ICommand SaveCommand { get; }

        public string? ScanText
        {
            get => _scanText;
            set => SetField(ref _scanText, value);
        }

        public string? ScanStatus
        {
            get => _scanStatus;
            set => SetField(ref _scanStatus, value);
        }

        public SaveButtonState SaveState
        {
            get => _saveState;
            set => SetField(ref _saveState, value);
        }

        private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return;
            }

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
