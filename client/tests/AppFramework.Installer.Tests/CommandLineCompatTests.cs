using AppFramework.Installer.Engine;

namespace AppFramework.Installer.Tests;

/// <summary>
/// G2-12：CommandLineCompat 解析器测试（纯函数、无 IO）。
/// 覆盖 Inno→Native 迁移路径的关键命令行场景：
/// - ST-12 在线更新拉起（/SP- /NORESTART /SUPPRESSMSGBOXES）
/// - 静默部署（/VERYSILENT / /SILENT）
/// - 卸载与修复（/UNINSTALL / /REPAIR）
/// - 组件选择（/COMPONENTS=）与目录指定（/DIR=）
/// - 测试家族（/FAMILY=，ST-18：写安装器软件分支配置）
/// - INI 文件记忆（/SAVEINF / /LOADINF）
/// - 未知开关容错
/// </summary>
public class CommandLineCompatTests
{
    // ===== 基本模式推导 =====

    [Fact]
    public void Parse_EmptyArgs_ReturnsInteractive()
    {
        var opts = CommandLineOptions.Parse([]);
        Assert.Equal(RunMode.Interactive, opts.Mode);
        Assert.True(opts.IsInteractive);
        Assert.False(opts.IsSilentFamily);
    }

    [Fact]
    public void Parse_VerySilent_ReturnsVerySilent()
    {
        var opts = CommandLineOptions.Parse(["/VERYSILENT"]);
        Assert.Equal(RunMode.VerySilent, opts.Mode);
        Assert.True(opts.IsSilentFamily);
        Assert.False(opts.IsInteractive);
    }

    [Fact]
    public void Parse_VShorthand_ReturnsVerySilent()
    {
        var opts = CommandLineOptions.Parse(["/V"]);
        Assert.Equal(RunMode.VerySilent, opts.Mode);
    }

    [Fact]
    public void Parse_Silent_ReturnsSilent()
    {
        var opts = CommandLineOptions.Parse(["/SILENT"]);
        Assert.Equal(RunMode.Silent, opts.Mode);
        Assert.True(opts.IsSilentFamily);
    }

    [Fact]
    public void Parse_Uninstall_ReturnsUninstall()
    {
        var opts = CommandLineOptions.Parse(["/UNINSTALL"]);
        Assert.Equal(RunMode.Uninstall, opts.Mode);
    }

    [Fact]
    public void Parse_UninstallerAlias_ReturnsUninstall()
    {
        var opts = CommandLineOptions.Parse(["/UNINSTALLER"]);
        Assert.Equal(RunMode.Uninstall, opts.Mode);
    }

    [Fact]
    public void Parse_Repair_ReturnsRepair()
    {
        var opts = CommandLineOptions.Parse(["/REPAIR"]);
        Assert.Equal(RunMode.Repair, opts.Mode);
    }

    // ===== ST-12 在线更新场景（关键路径） =====

    [Fact]
    public void Parse_ST12OnlineUpdateArgs_ResolvesToSilent()
    {
        // ST-12 在线更新调用：Process.Start(exe, "/SP- /NORESTART /SUPPRESSMSGBOXES")
        // 无 /VERYSILENT 也无 /SILENT，但 /SUPPRESSMSGBOXES 使 Interactive 降级为 Silent
        var opts = CommandLineOptions.Parse(["/SP-", "/NORESTART", "/SUPPRESSMSGBOXES"]);
        Assert.Equal(RunMode.Silent, opts.Mode);
        Assert.True(opts.SuppressStartPage);
        Assert.True(opts.NoRestart);
        Assert.True(opts.SuppressMsgBoxes);
    }

    // ===== 模式优先级 =====

    [Fact]
    public void Parse_UninstallOverridesAll()
    {
        // /UNINSTALL 优先级最高
        var opts = CommandLineOptions.Parse(["/UNINSTALL", "/VERYSILENT", "/REPAIR"]);
        Assert.Equal(RunMode.Uninstall, opts.Mode);
    }

    [Fact]
    public void Parse_VerySilentOverridesSilent()
    {
        var opts = CommandLineOptions.Parse(["/VERYSILENT", "/SILENT"]);
        Assert.Equal(RunMode.VerySilent, opts.Mode);
    }

    // ===== 值参数解析 =====

    [Fact]
    public void Parse_DirExtractsInstallDirectory()
    {
        var opts = CommandLineOptions.Parse(["/DIR=C:\\Program Files\\AppFramework"]);
        Assert.Equal(@"C:\Program Files\AppFramework", opts.InstallDirectory);
    }

    [Fact]
    public void Parse_DirWithQuotes_ExtractsCorrectly()
    {
        var opts = CommandLineOptions.Parse(["/DIR=\"C:\\Custom Path\""]);
        Assert.Equal(@"C:\Custom Path", opts.InstallDirectory);
    }

    [Fact]
    public void Parse_Components_ParsedAsList()
    {
        var opts = CommandLineOptions.Parse(["/COMPONENTS=app,drv_c2a4,py"]);
        Assert.Equal(3, opts.Components.Count);
        Assert.Contains("app", opts.Components);
        Assert.Contains("drv_c2a4", opts.Components);
        Assert.Contains("py", opts.Components);
        Assert.True(opts.HasExplicitComponents);
    }

    [Fact]
    public void Parse_ComponentsEmpty_NotExplicit()
    {
        var opts = CommandLineOptions.Parse(["/COMPONENTS="]);
        Assert.Empty(opts.Components);
        Assert.False(opts.HasExplicitComponents);
    }

    [Fact]
    public void Parse_NoComponents_IsNotExplicit()
    {
        var opts = CommandLineOptions.Parse([]);
        Assert.Empty(opts.Components);
        Assert.False(opts.HasExplicitComponents);
    }

    [Fact]
    public void Parse_SaveInfPath()
    {
        var opts = CommandLineOptions.Parse(["/SAVEINF=C:\\temp\\install.ini"]);
        Assert.Equal(@"C:\temp\install.ini", opts.SaveInfPath);
    }

    [Fact]
    public void Parse_LoadInfPath()
    {
        var opts = CommandLineOptions.Parse(["/LOADINF=D:\\config\\setup.ini"]);
        Assert.Equal(@"D:\config\setup.ini", opts.LoadInfPath);
    }

    [Fact]
    public void Parse_ServerConfigPath()
    {
        var opts = CommandLineOptions.Parse(["/SERVERCONFIG=\"D:\\site\\ServerProvisioning.json\""]);
        Assert.Equal(@"D:\site\ServerProvisioning.json", opts.ServerConfigPath);
    }

    [Fact]
    public void Parse_NoServerConfig_IsNull()
    {
        var opts = CommandLineOptions.Parse([]);
        Assert.Null(opts.ServerConfigPath);
    }

    // ===== 测试家族（ST-18 安装器软件分支） =====

    [Fact]
    public void Parse_Family_CapturesValue()
    {
        var opts = CommandLineOptions.Parse(["/FAMILY=hipot"]);
        Assert.Equal("hipot", opts.FamilyId);
    }

    [Fact]
    public void Parse_FamilyWithQuotes_ExtractsCorrectly()
    {
        var opts = CommandLineOptions.Parse(["/FAMILY=\"torque\""]);
        Assert.Equal("torque", opts.FamilyId);
    }

    [Fact]
    public void Parse_Family_CaseInsensitiveSwitchName()
    {
        var opts = CommandLineOptions.Parse(["/family=full"]);
        Assert.Equal("full", opts.FamilyId);
    }

    [Fact]
    public void Parse_NoFamily_FamilyIdNull()
    {
        // 未指定 /FAMILY → 不写分支配置（保持「空=全加载」既有行为）
        var opts = CommandLineOptions.Parse([]);
        Assert.Null(opts.FamilyId);
    }

    [Fact]
    public void Parse_FamilyEmptyValue_NotCaptured()
    {
        // "/FAMILY=" 空值不构成有效指定（等号后需有内容）
        var opts = CommandLineOptions.Parse(["/FAMILY="]);
        Assert.Null(opts.FamilyId);
    }

    [Fact]
    public void Parse_FamilyWithSilentMode_Coexists()
    {
        // 现场静默部署：/VERYSILENT /FAMILY=hipot /COMPONENTS=app
        var opts = CommandLineOptions.Parse(["/VERYSILENT", "/FAMILY=hipot", "/COMPONENTS=app"]);
        Assert.Equal(RunMode.VerySilent, opts.Mode);
        Assert.Equal("hipot", opts.FamilyId);
        Assert.True(opts.HasExplicitComponents);
    }

    // ===== 大小写不敏感 =====

    [Fact]
    public void Parse_CaseInsensitive_Silent()
    {
        var opts = CommandLineOptions.Parse(["/silent"]);
        Assert.Equal(RunMode.Silent, opts.Mode);
    }

    [Fact]
    public void Parse_CaseInsensitive_Dir()
    {
        var opts = CommandLineOptions.Parse(["/dir=E:\\Apps"]);
        Assert.Equal(@"E:\Apps", opts.InstallDirectory);
    }

    [Fact]
    public void Parse_CaseInsensitive_Components()
    {
        var opts = CommandLineOptions.Parse(["/components=app,py"]);
        Assert.Equal(2, opts.Components.Count);
    }

    // ===== 未知开关容错 =====

    [Fact]
    public void Parse_UnknownSwitches_IgnoredGracefully()
    {
        // 不应抛异常，未知开关静默忽略
        var opts = CommandLineOptions.Parse(["/UNKNOWNFLAG", "/ANOTHER=x", "/VERYSILENT"]);
        Assert.Equal(RunMode.VerySilent, opts.Mode);
    }

    [Fact]
    public void Parse_SuppressMsgBoxesOnly_DowngradesToSilent()
    {
        // 只有 /SUPPRESSMSGBOXES 无 /SILENT 也无 /VERYSILENT → Interactive 降级为 Silent
        var opts = CommandLineOptions.Parse(["/SUPPRESSMSGBOXES"]);
        Assert.Equal(RunMode.Silent, opts.Mode);
    }

    // ===== 辅助属性 =====

    [Fact]
    public void Parse_LogRequested()
    {
        var opts = CommandLineOptions.Parse(["/LOG"]);
        Assert.True(opts.LogRequested);
    }

    [Fact]
    public void Parse_Repair_IsNotSilentFamily()
    {
        var opts = CommandLineOptions.Parse(["/REPAIR"]);
        Assert.False(opts.IsSilentFamily);
    }

    [Fact]
    public void Parse_TrimWhitespace_InArgs()
    {
        // args 带前导/尾随空格应正常解析
        var opts = CommandLineOptions.Parse(["  /VERYSILENT  ", " /SP- "]);
        Assert.Equal(RunMode.VerySilent, opts.Mode);
        Assert.True(opts.SuppressStartPage);
    }
}
