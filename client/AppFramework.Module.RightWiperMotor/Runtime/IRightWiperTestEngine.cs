using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Runtime;

/// <summary>右边刷测试引擎公共契约；按档案类型选择高度检测或视觉检测流程。</summary>
public interface IRightWiperTestEngine
{
    Task<RightWiperTestSnapshot> RunAsync(string serialNumber, CancellationToken cancellationToken = default);
}
