using AppFramework.Installer.Model;
using AppFramework.Installer.Models;

namespace AppFramework.Installer.Engine;

/// <summary>
/// 安装步骤执行器抽象。引擎负责「组件过滤 / 修复跳过 / 已装检测 / 顺序与日志」等编排决策，
/// 具体动作由各实现承担（拷贝、跑 exe、装 Python 包、写注册表）。保持单一职责，新增步骤类型只加一个实现并在工厂登记。
/// </summary>
public interface IInstallStep
{
    /// <summary>此实现处理的 StepDef.Type。</summary>
    string HandlesType { get; }

    /// <summary>执行步骤动作（编排判断已由引擎完成）。失败抛 <see cref="InstallStepException"/>。</summary>
    void Execute(InstallContext ctx, StepDef step);
}
