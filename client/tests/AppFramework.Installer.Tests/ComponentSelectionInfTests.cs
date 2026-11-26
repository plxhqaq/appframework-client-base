using AppFramework.Installer.Engine;

namespace AppFramework.Installer.Tests;

/// <summary>
/// ST-18：组件选择记忆（/SAVEINF 写 /LOADINF 读）的 Family= 行兼容测试。
/// 新增 Family= 属追加语义：旧 INI（无该行）读回 null；Components= 解析不受新行影响，
/// 旧读者忽略未知行（向后兼容的对外契约）。
/// </summary>
public sealed class ComponentSelectionInfTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "appfw-inf", Guid.NewGuid().ToString("N"));

    public ComponentSelectionInfTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }
        catch
        {
            // 临时目录清理尽力而为，不影响用例结论
        }
    }

    [Fact]
    public void Save_WithFamily_WritesFamilyLine()
    {
        string path = Path.Combine(_dir, "install.ini");

        ComponentSelectionInf.Save(path, ["app", "drv_c2a4"], "torque");

        string text = File.ReadAllText(path);
        Assert.Contains("Components=app,drv_c2a4", text);
        Assert.Contains("Family=torque", text);
    }

    [Fact]
    public void Save_WithoutFamily_OmitsFamilyLine()
    {
        string path = Path.Combine(_dir, "install.ini");

        ComponentSelectionInf.Save(path, ["app"]);

        Assert.DoesNotContain("Family=", File.ReadAllText(path));
    }

    [Fact]
    public void SaveThenLoadFamily_RoundTrips()
    {
        string path = Path.Combine(_dir, "install.ini");

        ComponentSelectionInf.Save(path, ["app"], "hipot");

        Assert.Equal("hipot", ComponentSelectionInf.LoadFamily(path));
    }

    [Fact]
    public void LoadFamily_LegacyInfWithoutFamilyLine_ReturnsNull()
    {
        // 旧版安装器写出的记忆文件：仅 Components= 行（无 Family=）
        string path = Path.Combine(_dir, "legacy.ini");
        File.WriteAllText(path, "[Setup]\r\nComponents=app,py\r\n");

        Assert.Null(ComponentSelectionInf.LoadFamily(path));
        Assert.Equal(new[] { "app", "py" }, ComponentSelectionInf.Load(path));
    }

    [Fact]
    public void LoadFamily_MissingFile_ReturnsNull()
    {
        Assert.Null(ComponentSelectionInf.LoadFamily(Path.Combine(_dir, "nope.ini")));
    }

    [Fact]
    public void Load_IgnoresFamilyLine_ComponentsStillParsed()
    {
        string path = Path.Combine(_dir, "install.ini");
        File.WriteAllText(path, "[Setup]\r\nComponents=app,drv_scanner\r\nFamily=hipot\r\n");

        Assert.Equal(new[] { "app", "drv_scanner" }, ComponentSelectionInf.Load(path));
    }
}
