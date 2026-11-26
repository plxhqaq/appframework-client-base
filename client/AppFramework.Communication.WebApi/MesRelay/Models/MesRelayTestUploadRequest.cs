using System.Text.Json.Serialization;

namespace AppFramework.Communication.WebApi.MesRelay.Models;

/// <summary>POST /UploadData/StartworkCheck 请求体。</summary>
public sealed class MesRelayStartworkCheckRequest
{
    [JsonPropertyName("lineCode")] public string? LineCode { get; set; }
    [JsonPropertyName("workStationCode")] public string? WorkStationCode { get; set; }
    [JsonPropertyName("sn")] public string? Sn { get; set; }
}

/// <summary>POST /UploadData/Finishwork 请求体。</summary>
public sealed class MesRelayFinishworkRequest
{
    [JsonPropertyName("lineCode")] public string? LineCode { get; set; }
    [JsonPropertyName("workStationCode")] public string? WorkStationCode { get; set; }
    [JsonPropertyName("sn")] public string? Sn { get; set; }
    [JsonPropertyName("isOk")] public bool? IsOk { get; set; }
    [JsonPropertyName("workStationResult")] public int? WorkStationResult { get; set; }
    [JsonPropertyName("checkDetailList")] public List<MesRelayFinishworkCheckDetail> CheckDetailList { get; set; } = [];
}

public sealed class MesRelayFinishworkCheckDetail
{
    [JsonPropertyName("itemCode")] public string? ItemCode { get; set; }
    [JsonPropertyName("itemName")] public string? ItemName { get; set; }
    [JsonPropertyName("itemValue")] public string? ItemValue { get; set; }
    [JsonPropertyName("isOk")] public bool? IsOk { get; set; }
    [JsonPropertyName("itemResult")] public int? ItemResult { get; set; }
    [JsonPropertyName("itemTime")] public DateTimeOffset? ItemTime { get; set; }
    [JsonPropertyName("upperLimit")] public string? UpperLimit { get; set; }
    [JsonPropertyName("lowerLimit")] public string? LowerLimit { get; set; }
    [JsonPropertyName("standardValue")] public string? StandardValue { get; set; }
}
