using System.Windows.Documents;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 文档阅读窗（ST-14）的视图模型：只承载“正在读的这一篇”的展示状态。
    /// <para>
    /// 拆出本页的原因：文档页改成单列卡片流后不再有两栏空间，阅读区独立成非模态窗
    /// （<see cref="View.Setting.DocumentReaderWindow"/>，由 <see cref="DocumentReaderLauncher"/> 打开并单实例复用）。
    /// 页面 VM（<see cref="DocumentsViewModel"/>）负责取文档（本地读盘 / 在线流式获取 + Markdown 渲染），
    /// 取到结果后写进本 VM；本 VM 只负责展示与“交系统默认程序打开”这一个动作，不再回查页面状态。
    /// </para>
    /// </summary>
    public class DocumentReaderViewModel : ViewModelBase
    {
        private readonly INotificationService _notification;

        public DocumentReaderViewModel(INotificationService notification)
        {
            _notification = notification;
            OpenWithSystemCommand = ReactiveCommand.Create(OpenCurrentWithSystem, this.WhenAnyValue(x => x.HasCurrentFile));
        }

        private FlowDocument? _document;
        /// <summary>当前渲染出的文档（Markdown/文本族）；富格式为空，卡头副提示说明改用系统程序打开。</summary>
        public FlowDocument? Document
        {
            get => _document;
            set
            {
                this.RaiseAndSetIfChanged(ref _document, value);
                this.RaisePropertyChanged(nameof(HasDocument));
            }
        }

        /// <summary>是否有可内嵌渲染的正文（决定阅读区与空态占位谁可见）。</summary>
        public bool HasDocument => Document is not null;

        private string _title = string.Empty;
        /// <summary>卡头标题（文档标题，非窗口标题）。</summary>
        public string Title
        {
            get => _title;
            set => this.RaiseAndSetIfChanged(ref _title, value);
        }

        private string _hint = string.Empty;
        /// <summary>卡头副提示（来源/大小/hash/“该格式请用系统程序打开”等）。</summary>
        public string Hint
        {
            get => _hint;
            set => this.RaiseAndSetIfChanged(ref _hint, value);
        }

        private bool _isBusy;
        /// <summary>是否正在取文档（下载/读盘/渲染），阅读区转圈遮罩用。</summary>
        public bool IsBusy
        {
            get => _isBusy;
            set => this.RaiseAndSetIfChanged(ref _isBusy, value);
        }

        private string _currentFilePath = string.Empty;
        /// <summary>当前文档的本地绝对路径（在线查看也已落到本地缓存），供“用系统程序打开”。</summary>
        public string CurrentFilePath
        {
            get => _currentFilePath;
            set
            {
                this.RaiseAndSetIfChanged(ref _currentFilePath, value);
                this.RaisePropertyChanged(nameof(HasCurrentFile));
            }
        }

        /// <summary>是否已有一份可交系统程序打开的本地文件。</summary>
        public bool HasCurrentFile => CurrentFilePath.Length > 0 && System.IO.File.Exists(CurrentFilePath);

        public ReactiveCommand<RxVoid, RxVoid> OpenWithSystemCommand { get; }

        private void OpenCurrentWithSystem()
        {
            string path = CurrentFilePath;
            if (path.Length == 0 || !System.IO.File.Exists(path))
            {
                _notification.Warning(LanguageManager.Instance["DO_NoCurrentFile"]);
                return;
            }

            DocumentOpener.OpenExternal(path, _notification);
        }
    }
}
