using AppFramework.Installer.Model;
using AppFramework.Installer.Models;

namespace AppFramework.Installer.Tests;

/// <summary>
/// ST-18：安装器「测试家族」清单护栏。事实源与生产同路径（InstallManifest.Load()：
/// exe 旁 sidecar 优先，回退 bootstrapper 内嵌 components.manifest.json）。
/// 锁的是决策冻结项（家族 Id 集合、默认家族、full=空集合全加载、hipot 无额外驱动、
/// 推荐组件必须存在于组件目录）；不锁驱动推荐清单的具体增减。
/// </summary>
public class InstallFamiliesTests
{
    private static readonly InstallManifest Manifest = InstallManifest.Load();

    [Fact]
    public void Families_ContainTorqueHipotFull()
    {
        string[] ids = Manifest.Families.Select(f => f.Id).ToArray();
        Assert.Contains("torque", ids);
        Assert.Contains("hipot", ids);
        Assert.Contains("full", ids);
    }

    [Fact]
    public void Families_ContainResistanceHipotFull()
    {
        string[] ids = Manifest.Families.Select(f => f.Id).ToArray();
        Assert.Contains("resistance", ids);
        Assert.Contains("hipot", ids);
        Assert.Contains("full", ids);
    }

    [Fact]
    public void Families_ContainMotor_WithRightWiperAdbAndroidAndModbusTcp()
    {
        FamilyDef motor = Manifest.Families.Single(f => f.Id == "motor");
        Assert.Equal("电机综合测试", motor.ProductName);
        Assert.Equal(["RightWiperMotor", "RightWiperVision"], motor.ModuleIds);
        Assert.Equal(
            ["ModbusTcp", "AdbAndroid", "ScanUsb", "ScanSerial", "ScanEthernetClient", "ScanEthernetServer"],
            motor.HardwareIds);
        Assert.Contains("drv_scanner", motor.RecommendedComponents);
        Assert.Contains("drv_adb", motor.RecommendedComponents);
    }

    [Fact]
    public void Families_ContainServoPress_WithXinjePluginAndNoGenericPlc()
    {
        // 压机分支没有通用 PLC：硬件段登记压机插件真身，「PLC 连接」页签才不会被插件清单带回来。
        FamilyDef servopress = Manifest.Families.Single(f => f.Id == "servopress");
        Assert.Equal("伺服压机测试", servopress.ProductName);
        Assert.Equal(["ServoPress"], servopress.ModuleIds);
        Assert.Contains("XinjeHpfServoPress", servopress.HardwareIds);
        Assert.DoesNotContain("ModbusRtu", servopress.HardwareIds);
        Assert.Contains("drv_usb485", servopress.RecommendedComponents);
    }

    [Fact]
    public void Families_ContainResistance_WithNoDriverComponents()
    {
        FamilyDef resistance = Manifest.Families.Single(f => f.Id == "resistance");
        Assert.Equal("电容电阻测试", resistance.ProductName);
        Assert.Equal(new[]
        {
            "EcgInternalResistance", "InsulationResistance", "Capacitance"
        }, resistance.ModuleIds);
        Assert.Equal(new[]
        {
            "KeyenceMc", "TH2518A30", "TH2690", "UC2836B", "ModbusTcp", "ModbusRtu",
            "ScanUsb", "ScanSerial", "ScanEthernetClient", "ScanEthernetServer"
        }, resistance.HardwareIds);
        Assert.DoesNotContain(resistance.RecommendedComponents,
            c => c.StartsWith("drv_", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Families_HaveExactlyOneDefault_AndItIsFull()
    {
        FamilyDef only = Assert.Single(Manifest.Families, f => f.IsDefault);
        Assert.Equal("full", only.Id);
    }

    [Fact]
    public void Families_HipotFamily_HasNoDriverComponents()
    {
        // 「绝缘耐压无需额外驱动」：推荐组件不得含任何 drv_ 前缀（决策冻结）
        FamilyDef hipot = Manifest.Families.Single(f => f.Id == "hipot");
        Assert.DoesNotContain(hipot.RecommendedComponents,
            c => c.StartsWith("drv_", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Families_TorqueFamily_RecommendsExpectedDrivers()
    {
        FamilyDef torque = Manifest.Families.Single(f => f.Id == "torque");
        Assert.Contains("drv_c2a4", torque.RecommendedComponents);
        Assert.Contains("drv_usb485", torque.RecommendedComponents);
        Assert.Contains("drv_scanner", torque.RecommendedComponents);
    }

    [Fact]
    public void Families_AdbHardware_RecommendAdbDriver()
    {
        // 仅含 AdbAndroid 硬件的家族（电机/全功能）默认勾选 ADB 驱动；扭矩分支编译期不含 Android（full/motor 才有），
        // 故扭矩不得声明 AdbAndroid，也不得推荐 drv_adb，否则清单与裁剪不一致
        FamilyDef torque = Manifest.Families.Single(f => f.Id == "torque");
        Assert.DoesNotContain("AdbAndroid", torque.HardwareIds);
        Assert.DoesNotContain("drv_adb", torque.RecommendedComponents);
        Assert.Contains("drv_adb", Manifest.Families.Single(f => f.Id == "motor").RecommendedComponents);
    }

    [Fact]
    public void Steps_ContainSingleExtractAdb_ToAppAdbRoot()
    {
        StepDef step = Assert.Single(Manifest.Steps, s => s.Id == "extract_adb");
        Assert.Equal("ExtractZip", step.Type);
        Assert.Equal("drv_adb", step.Component);
        Assert.Equal("media/ADB/platform-tools.zip", step.Source);
        Assert.Equal("{app}\\adb", step.Target);
        Assert.True(step.StripFirstDirectory, "ADB zip 顶层为 platform-tools/，必须摊平到 {app}\\adb 根");
        Assert.True(Manifest.Components.Any(c => c.Id == "drv_adb"), "组件目录缺少 drv_adb");
    }

    [Fact]
    public void Families_FullFamily_UsesEmptyCollections_LoadAll()
    {
        // 空集合 = 客户端不裁剪（全加载）——前向兼容未来新增模块/硬件自动纳入
        FamilyDef full = Manifest.Families.Single(f => f.Id == "full");
        Assert.Empty(full.ModuleIds);
        Assert.Empty(full.HardwareIds);
    }

    [Fact]
    public void Families_RecommendedComponents_AllExistInComponentCatalog()
    {
        HashSet<string> known = Manifest.Components.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (FamilyDef family in Manifest.Families)
        {
            foreach (string id in family.RecommendedComponents)
            {
                Assert.True(known.Contains(id), $"家族 {family.Id} 推荐了组件目录中不存在的 Id：{id}");
            }
        }
    }

    [Fact]
    public void Families_ToSelection_MapsAllFields()
    {
        FamilyDef hipot = Manifest.Families.Single(f => f.Id == "hipot");
        BranchSelection selection = hipot.ToSelection();
        Assert.Equal(hipot.Id, selection.Branch);
        Assert.Equal(hipot.Label, selection.DisplayName);
        Assert.Equal(hipot.ModuleIds, selection.ModuleIds);
        Assert.Equal(hipot.HardwareIds, selection.HardwareIds);
    }

    [Fact]
    public void Steps_GrantDataAcl_RunsAfterCopyApp_WithDataTarget()
    {
        // B3：{app}\Data 授权必须在文件拷完后执行（Data 根已存在），且目标固定为 Data 根
        int copyIndex = Manifest.Steps.ToList().FindIndex(s => s.Type == "CopyFiles" && s.Target == "{app}");
        int aclIndex = Manifest.Steps.ToList().FindIndex(s => s.Type == "GrantDirectoryWrite");

        Assert.True(copyIndex >= 0, "清单缺少 copy_app（CopyFiles → {app}）步骤");
        Assert.True(aclIndex > copyIndex, "GrantDirectoryWrite 必须排在 copy_app 之后（先拷文件再授权）");

        StepDef acl = Manifest.Steps[aclIndex];
        Assert.Equal("app", acl.Component);
        Assert.NotNull(acl.Targets);
        Assert.Contains("{app}\\Data", acl.Targets!);
    }

    [Fact]
    public void Steps_ContainSingleWriteVersionBranchStep()
    {
        StepDef step = Assert.Single(Manifest.Steps, s => s.Type == "WriteVersionBranchJson");
        Assert.Equal("app", step.Component);
        Assert.Equal("{app}\\VersionBranch.json", step.Target);
    }
}
