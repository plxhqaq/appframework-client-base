using AppFramework.Installer.Models;

namespace AppFramework.Installer.Tests;

/// <summary>
/// 驱动与额外安装包的安装策略护栏：默认「拉起厂商向导、人工按顺序点完」，不优先静默。
/// 现场教训：npcap 带 /S 会失败（很多厂商 exe 压根不支持静默），强推参数只会得到
/// 「退出码 0 但驱动没装上」的假成功，比直接失败更难排查。
/// 事实源同为 InstallManifest.Load()（exe 旁 sidecar 优先，回退内嵌清单）。
/// </summary>
public class DriverInstallPolicyTests
{
    private static readonly InstallManifest Manifest = InstallManifest.Load();

    /// <summary>已现场确认确实支持静默的例外（必须同时校验其参数语义不可省）。</summary>
    private static readonly string[] SilentExemptStepIds = ["python_runtime"];

    private static StepDef Step(string id) =>
        Assert.Single(Manifest.Steps, s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData("mini_bus")]
    [InlineData("npcap")]
    [InlineData("ch341")]
    [InlineData("idmvs")]
    [InlineData("wps")]
    public void VendorInstallers_MustBeManual_AndCarryNoSilentArgs(string id)
    {
        StepDef step = Step(id);

        Assert.Equal("RunExe", step.Type);
        Assert.True(step.Manual, $"步骤 {id} 必须标 manual:true —— 驱动/额外安装包默认人工拉起向导");
        Assert.True(string.IsNullOrWhiteSpace(step.Args),
            $"步骤 {id} 不得带静默参数（当前：{step.Args}）；未验证的 /S 会造成假成功");
        // 人工步骤的可见性由执行器兜底（hideWindow 对 manual 无效），文案须让现场知道要动手点
        Assert.Contains("手动", step.DisplayName, StringComparison.Ordinal);
    }

    [Fact]
    public void C2A4_Npcap_RunsAfterMiniBus_AndSameComponent()
    {
        // C2A4 采集卡依赖：Mini Bus 装完才能拉起 npcap（引擎按 steps 顺序严格串行，顺序只能靠清单）
        int miniBus = Manifest.Steps.ToList().FindIndex(s => s.Id == "mini_bus");
        int npcap = Manifest.Steps.ToList().FindIndex(s => s.Id == "npcap");

        Assert.True(miniBus >= 0 && npcap >= 0, "清单缺少 mini_bus / npcap 步骤");
        Assert.True(miniBus < npcap, "npcap 必须排在 Mini Bus 之后安装");
        Assert.Equal("drv_c2a4", Step("mini_bus").Component);
        Assert.Equal("drv_c2a4", Step("npcap").Component);
    }

    [Fact]
    public void RunExeSteps_AnySilentStep_MustBeOnTheExemptList()
    {
        // 前向护栏：以后新增的厂商安装器若默认带 args（想走静默），必须显式进例外名单并在此说明，
        // 否则本测试直接失败——防止有人顺手把 /S 加回清单。
        foreach (StepDef step in Manifest.Steps.Where(s =>
                     string.Equals(s.Type, "RunExe", StringComparison.OrdinalIgnoreCase)))
        {
            if (!string.IsNullOrWhiteSpace(step.Args))
            {
                Assert.Contains(step.Id, SilentExemptStepIds);
                Assert.False(step.Manual, $"例外步骤 {step.Id} 走静默，不应同时标 manual");
            }
            else
            {
                Assert.True(step.Manual, $"步骤 {step.Id} 既无参数又未标 manual：要么人工拉起，要么进静默例外名单");
            }
        }
    }

    [Fact]
    public void PythonRuntime_SilentExempt_MustKeepInstallAllUsers()
    {
        // 静默例外的前提参数不能丢：装成 per-user 时 HKLM 的 PythonCore\3.13\InstallPath 写不出来，
        // 后续 python_packages 与应用侧探测都会失效。
        StepDef python = Step("python_runtime");
        Assert.NotNull(python.Args);
        Assert.Contains("InstallAllUsers=1", python.Args!, StringComparison.Ordinal);
        Assert.Contains("/quiet", python.Args!, StringComparison.Ordinal);
        Assert.Equal("PythonInstalled", python.Detection?.Type);
    }
}
