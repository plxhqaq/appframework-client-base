// ============================================================================
//  文件：HipotTestProfileSectionEditorViewModel.cs
//  说明：绝缘耐压测试模块档案段编辑器 ViewModel。
//        承载一个 HipotTestProfileSection 实例，属性直接读写该实例；
//        变更时经宿主注入的 changed 回调标脏。宿主仅经 IProfileSectionEditor
//        契约载入/取回段实例，不认识本模块私有字段（依赖倒置）。
//        字段最小集：条码校验正则（空=不校验）与单轮整体超时（秒）。
// ============================================================================

using System.Runtime.CompilerServices;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.HipotTest.Models;
using AppFramework.Service.Profile.Models;
using ReactiveUI;

namespace AppFramework.Module.HipotTest.UI.ViewModels
{
    /// <summary>
    /// 绝缘耐压档案段编辑器：把 <see cref="HipotTestProfileSection"/> 各字段以可绑定属性
    /// 暴露给 <c>HipotTestProfileSectionEditorView</c>，编辑直接落到载入的段实例。
    /// </summary>
    public sealed class HipotTestProfileSectionEditorViewModel : ViewModelBase, IProfileSectionEditor
    {
        private HipotTestProfileSection _section = new();
        private Action _changed = () => { };

        /// <inheritdoc />
        public IModuleProfileSection? Section => _section;

        /// <inheritdoc />
        /// <remarks>
        /// 宿主每次进入编辑区都新建本实例后调用一次 <see cref="Load"/>（换段发生在绑定建立前，
        /// 无需逐项通知刷新）；传入段类型不符（异常档案）时回退默认段。
        /// </remarks>
        public void Load(IModuleProfileSection? section, Action changed)
        {
            _changed = changed ?? (() => { });
            _section = section as HipotTestProfileSection ?? new HipotTestProfileSection();
        }

        /// <summary>字段写入：值变化才落段实例、通知视图并回调宿主标脏</summary>
        private void Set<T>(T value, T current, Action<T> assign, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(current, value))
            {
                return;
            }

            assign(value);
            this.RaisePropertyChanged(name);
            _changed();
        }

        /// <summary>
        /// 序列号校验规则（正则；空 = 不校验，仅要求非空条码）。
        /// 校验状态在条码非空时按本规则匹配，不匹配按校验失败回退待机。
        /// </summary>
        public string SerialNumberPattern
        {
            get => _section.SerialNumberPattern;
            set => Set(value, _section.SerialNumberPattern, v => _section.SerialNumberPattern = v);
        }

        /// <summary>
        /// 单轮测试整体超时（秒；默认 600 适配两步各 60s + 上升/稳定余量的 2-3 分钟流程；
        /// 超时未收满两步结果按已收数据合成、缺失步骤判 NG）。
        /// </summary>
        public int OverallTimeoutSeconds
        {
            get => _section.OverallTimeoutSeconds;
            set => Set(value, _section.OverallTimeoutSeconds, v => _section.OverallTimeoutSeconds = v);
        }
    }
}
