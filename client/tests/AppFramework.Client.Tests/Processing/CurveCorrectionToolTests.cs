using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Correction;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 曲线校正（<c>Correct.Curve</c>）双轴语义护栏。
///
/// 语义契约：X 轴与 Y 轴各自一组「方式 + 参数」，互不影响。X 轴默认 None，
/// 因此存量档案（没有 xMode 键）必须保持「只校正 Y、X 原样透传」的旧行为；
/// X 恒等校正还必须复用上游数组，大曲线（数十万点）下不做无意义的一整份拷贝。
/// 纯内存、确定性，不依赖 UI/数据库。
/// </summary>
public sealed class CurveCorrectionToolTests
{
    private static CurveData SampleCurve() => new([0, 1, 2], [10, 20, 30]);

    private static ToolExecutionContext Context(CurveData curve, Dictionary<string, object?> parameters)
        => new([new NodeOutput { Curve = curve }], ["curve"], parameters, "曲线校正");

    private static ToolResult Execute(CurveData curve, Dictionary<string, object?> parameters)
        => new CurveCorrectionTool().Execute(Context(curve, parameters));

    [Fact]
    public void XAxis_Linear_ChangesXOnly()
    {
        ToolResult result = Execute(SampleCurve(), new() { ["mode"] = "None", ["xMode"] = "Linear", ["xK"] = 2d, ["xB"] = 1d });

        Assert.True(result.IsSuccess, result.Error);
        CurveData corrected = Assert.IsType<CurveData>(result.OutputCurve);
        Assert.Equal(new double[] { 1d, 3d, 5d }, corrected.X);
        Assert.Equal(new double[] { 10d, 20d, 30d }, corrected.Y);
    }

    [Fact]
    public void XAxis_MissingMode_KeepsUpstreamXArray()
    {
        // 存量档案没有 xMode 键：读默认 None，X 必须原样透传（同一份数组，不做拷贝）
        CurveData curve = SampleCurve();

        ToolResult result = Execute(curve, new() { ["mode"] = "None" });

        Assert.True(result.IsSuccess, result.Error);
        Assert.Same(curve.X, result.OutputCurve!.X);
    }

    [Fact]
    public void XAxis_Auto_UsesFittedParameters()
    {
        // Auto 只读编辑器固化好的 resolvedX*：运行时不再重复拟合
        ToolResult result = Execute(SampleCurve(), new()
        {
            ["mode"] = "None",
            ["xMode"] = "Auto",
            ["resolvedXMode"] = "Linear",
            ["resolvedXK"] = 2d,
            ["resolvedXB"] = 1d
        });

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(new double[] { 1d, 3d, 5d }, result.OutputCurve!.X);
    }

    [Fact]
    public void XAxis_Auto_WithoutFittedParameters_Fails()
    {
        ToolResult result = Execute(SampleCurve(), new() { ["mode"] = "None", ["xMode"] = "Auto" });

        Assert.False(result.IsSuccess);
        // X 轴 Auto 与 Y 轴同口径：未拟合时提示回编辑器选目标/实测曲线文件
        Assert.Contains("目标曲线", result.Error);
    }

    [Fact]
    public void YAxis_Scale_LeavesXUntouched()
    {
        CurveData curve = SampleCurve();

        ToolResult result = Execute(curve, new() { ["mode"] = "Scale", ["k"] = 2d });

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(new double[] { 20d, 40d, 60d }, result.OutputCurve!.Y);
        Assert.Same(curve.X, result.OutputCurve!.X);
    }

    [Fact]
    public void BothAxes_Offset_AppliedIndependently()
    {
        ToolResult result = Execute(SampleCurve(), new()
        {
            ["xMode"] = "Offset",
            ["xB"] = 10d,
            ["mode"] = "Offset",
            ["b"] = 5d
        });

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(new double[] { 10d, 11d, 12d }, result.OutputCurve!.X);
        Assert.Equal(new double[] { 15d, 25d, 35d }, result.OutputCurve!.Y);
    }
}
