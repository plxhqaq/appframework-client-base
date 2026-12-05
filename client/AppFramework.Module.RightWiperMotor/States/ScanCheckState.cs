using AppFramework.Module.Integration;

namespace AppFramework.Module.RightWiperMotor.States;

/// <summary>
/// 等待扫码状态：PLC 启动信号已到、本地无码且开启自动扫码时进入。
/// 驻留轮询与校验统一走 <see cref="ScanStepStateBase{THost}"/>：
/// 取到码 → 档案规则 + MES 预检 → 绑定序列号并触发 Start；
/// 校验拒绝由 RightWiperContext 清码、写 PLC Start=0，并在回待机后显示提示；
/// 扫码超时（<see cref="RightWiperContext.ScanTimeoutMs"/>，0 = 不限时）只回退待机。
/// 扫码枪的周期触发与超时对时由扫码路由负责，本状态只兜底校验与回退。
/// </summary>
public sealed class ScanCheckState : ScanStepStateBase<RightWiperContext>
{
    public ScanCheckState(RightWiperContext context) : base(context)
    {
    }

    public override string Name => RightWiperStates.ScanCheck;
}
