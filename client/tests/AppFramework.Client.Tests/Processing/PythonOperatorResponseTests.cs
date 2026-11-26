using AppFramework.Data.Processing.Tools.Python;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// <see cref="PythonOperatorRunner"/> 的 stdout 单行协议解码（H7-B2 收尾：Newtonsoft <c>JObject</c> → <c>JsonDocument</c>）。
///
/// 为什么值得测（G1-7）：跨进程 IPC 的 JSON 库切换不会有编译错误，失败全是运行期静默退化——
/// <c>ok</c> 判真、缺 <c>result</c>、<c>result:null</c>、非法 JSON 不抛异常只回 Fail、以及 result 的
/// <c>ToObject&lt;T&gt;</c> 宽松解码（大小写不敏感 + 字符串枚举）都肉眼不可见。此工程实际算子只跑 <c>double</c>，
/// 但读侧选项是为将来的 DTO 结果预留，故一并锁定。不启进程，直接对 <see cref="PythonOperatorRunner.ParseResponse{T}"/>
/// （internal，经 InternalsVisibleTo 对本 .Tests 工程开放）喂字符串。纯内存、确定性。
/// </summary>
public sealed class PythonOperatorResponseTests
{
    [Fact]
    public void ParseResponse_OkWithNumber_DecodesResult()
    {
        PythonOperationResult<double> r = PythonOperatorRunner.ParseResponse<double>("""{"ok":true,"result":0.75}""");

        Assert.True(r.Success);
        Assert.Equal(0.75, r.Result!);
        Assert.Null(r.Error);
    }

    [Fact]
    public void ParseResponse_NotOk_ReturnsErrorFromProtocol()
    {
        PythonOperationResult<double> r = PythonOperatorRunner.ParseResponse<double>("""{"ok":false,"error":"gmm failed"}""");

        Assert.False(r.Success);
        Assert.Equal("gmm failed", r.Error);
    }

    [Fact]
    public void ParseResponse_MissingResult_Fails()
    {
        PythonOperationResult<double> r = PythonOperatorRunner.ParseResponse<double>("""{"ok":true}""");

        Assert.False(r.Success);
        Assert.Contains("result", r.Error);
    }

    [Fact]
    public void ParseResponse_NullResult_Fails()
    {
        PythonOperationResult<double> r = PythonOperatorRunner.ParseResponse<double>("""{"ok":true,"result":null}""");

        Assert.False(r.Success);
    }

    [Fact]
    public void ParseResponse_MalformedJson_FailsWithoutThrowing()
    {
        PythonOperationResult<double> r = PythonOperatorRunner.ParseResponse<double>("not json");

        Assert.False(r.Success);
        Assert.Contains("解析失败", r.Error);
    }

    /// <summary>result 的 DTO 形态：属性用 PascalCase、含枚举——验证读侧大小写不敏感 + 枚举按名解码。</summary>
    public sealed class OperatorDto
    {
        public double Threshold { get; set; }
        public Kind Category { get; set; }
    }

    public enum Kind
    {
        None,
        Low,
        High,
    }

    [Fact]
    public void ParseResponse_Dto_DecodesCaseInsensitiveKeysAndStringEnum()
    {
        // result 用小写属性名 + 字符串枚举：STJ 读侧须按大小写不敏感、枚举按名解码（对齐迁移前 Newtonsoft ToObject<T>）
        PythonOperationResult<OperatorDto> r = PythonOperatorRunner.ParseResponse<OperatorDto>(
            """{"ok":true,"result":{"threshold":2.5,"category":"High"}}""");

        Assert.True(r.Success);
        Assert.Equal(2.5, r.Result!.Threshold);
        Assert.Equal(Kind.High, r.Result!.Category);
    }
}
