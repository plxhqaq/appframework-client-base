// ============================================================================
//  文件：ServoPressStepEditorWindow.xaml.cs
//  说明：步序参数编辑弹窗的窗口生命周期（保持 ViewModel 无 WPF 依赖）。
//        编辑语义：以传入步序的 Clone() 为工作副本开窗，用户点「确定」才把
//        工作副本 CopyFrom 写回原步；点「取消」或关窗 → 原步零改动。
//        写回不含 StepSortNumber（序号由列表重排统一管理，见 ServoPressStep.CopyFrom）。
//        显隐/标签/校验判据全部在 ServoPressStepRowViewModel（源自
//        ServoPressStepFieldRules），本类只负责开窗、复核与收结果。
// ============================================================================

using System.Windows;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.UI.ViewModels;
using AppFramework.UI.Controls;

namespace AppFramework.Module.ServoPress.UI.Views
{
    /// <summary>
    /// 步序参数编辑弹窗（模态）：内容区 DataContext = 单步工作副本行代理。
    /// 由列表页在双击卡片 / 「修改」/ 新增后调用 <see cref="Edit"/> 打开。
    /// </summary>
    public partial class ServoPressStepEditorWindow : AntWindow
    {
        /// <summary>构造：仅装配 XAML 组件（DataContext 由 <see cref="Edit"/> 注入）</summary>
        public ServoPressStepEditorWindow()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 模态编辑一步参数：确定返回 <see langword="true"/>（工作副本已写回 <paramref name="target"/>），
        /// 取消返回 <see langword="false"/>（<paramref name="target"/> 保持原样）。
        /// </summary>
        /// <param name="targetRow">档案段里的真实步序行（写回目标）</param>
        public bool Edit(ServoPressStepRowViewModel targetRow)
        {
            ArgumentNullException.ThrowIfNull(targetRow);

            // 工作副本的变更回调给空委托：弹窗内编辑不即时标脏，确定才落地；
            // 沿用 owner 以便范围同步按钮可用
            ServoPressStepRowViewModel row = targetRow.CreateWorkingCopy(() => { });
            DataContext = row;

            bool confirmed = ShowDialog() == true;
            if (confirmed)
            {
                targetRow.Model.CopyFrom(row.Model);
                targetRow.RefreshDisplay();
            }

            return confirmed;
        }

        /// <summary>确定：判定上下限颠倒时不关窗（错误行已就地显示，改对即可再点）</summary>
        private void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            if (DataContext is ServoPressStepRowViewModel { CanCommit: false })
            {
                return;
            }

            DialogResult = true;
        }

        /// <summary>取消：不写回，直接关窗</summary>
        private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
