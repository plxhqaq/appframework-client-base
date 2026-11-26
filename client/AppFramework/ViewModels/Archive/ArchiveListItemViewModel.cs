using AppFramework.Core.Share.ViewModels;
using ReactiveUI;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 档案列表项 ViewModel（左侧列表的轻量展示行：名称/描述/修改时间/版本）。
    /// </summary>
    public class ArchiveListItemViewModel : ViewModelBase
    {
        private string _name = string.Empty;
        private string _description = string.Empty;
        private string _moduleId = string.Empty;
        private string _moduleText = string.Empty;
        private DateTime _modifiedAt;
        private int _version = 1;

        /// <summary>档案名称（唯一键）</summary>
        public string Name
        {
            get => _name;
            set => this.RaiseAndSetIfChanged(ref _name, value);
        }

        /// <summary>归属测试模块标识（ModuleId）</summary>
        public string ModuleId
        {
            get => _moduleId;
            set => this.RaiseAndSetIfChanged(ref _moduleId, value);
        }

        /// <summary>归属测试模块显示名（列表列展示；空 ModuleId 为未分类提示）</summary>
        public string ModuleText
        {
            get => _moduleText;
            set => this.RaiseAndSetIfChanged(ref _moduleText, value);
        }

        /// <summary>档案描述</summary>
        public string Description
        {
            get => _description;
            set => this.RaiseAndSetIfChanged(ref _description, value);
        }

        /// <summary>最后修改时间</summary>
        public DateTime ModifiedAt
        {
            get => _modifiedAt;
            set => this.RaiseAndSetIfChanged(ref _modifiedAt, value);
        }

        /// <summary>档案版本号</summary>
        public int Version
        {
            get => _version;
            set => this.RaiseAndSetIfChanged(ref _version, value);
        }

        /// <summary>修改时间显示文本</summary>
        public string ModifiedAtText => ModifiedAt.ToString("yyyy-MM-dd HH:mm");

        /// <summary>版本显示文本</summary>
        public string VersionText => $"v{Version}";
    }
}
