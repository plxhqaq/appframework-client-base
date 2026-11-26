using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.MesRelay.Models;

/// <summary>UploadData StartworkCheck/Finishwork 共用的响应信封。</summary>
public sealed class MesRelayUploadDataResponse
{
    [JsonPropertyName("httpStatusCode")] public int HttpStatusCode { get; set; }
    [JsonPropertyName("isSuccess")] public bool? IsSuccess { get; set; }
    [JsonPropertyName("backResult")] public MesRelayStartworkCheckResult? BackResult { get; set; }
    [JsonPropertyName("errorMsg")] public string? ErrorMsg { get; set; }
    [JsonPropertyName("exceptionMsg")] public JsonElement? ExceptionMsg { get; set; }

    /// <summary>拼接服务端错误与异常信息；供调用失败和 fail-closed 决策复用。</summary>
    public string DescribeFailure()
    {
        List<string> parts = [];
        if (!string.IsNullOrWhiteSpace(ErrorMsg))
        {
            parts.Add(ErrorMsg.Trim());
        }

        if (ExceptionMsg is { } exception
            && exception.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
        {
            string text = exception.ValueKind == JsonValueKind.String
                ? exception.GetString() ?? string.Empty
                : exception.GetRawText();
            if (!string.IsNullOrWhiteSpace(text))
            {
                parts.Add(text.Trim());
            }
        }

        return string.Join("；", parts);
    }
}

public sealed class MesRelayStartworkCheckResult
{
    [JsonPropertyName("startCode")] public int? StartCode { get; set; }
    [JsonPropertyName("ngType")] public int? NgType { get; set; }
    [JsonPropertyName("ngTypeDesc")] public string? NgTypeDesc { get; set; }
}
