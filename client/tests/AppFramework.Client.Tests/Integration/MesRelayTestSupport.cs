using System.Net;
using System.Text;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Client.Tests.Integration;

internal sealed class MesRelayTestConfig : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "appfw-mes-upload-data", Guid.NewGuid().ToString("N"));

    public MesRelayTestConfig()
    {
        Directory.CreateDirectory(_directory);
        Manager = new ConfigManager(new ConfigOptions
        {
            BaseDirectory = _directory,
            EnableFileWatcher = false,
        });
    }

    public ConfigManager Manager { get; }

    public void Set(MesRelayApiSettings settings) => Manager.Set(settings);

    public void Dispose()
    {
        Manager.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Temporary configuration cleanup must not change the test outcome.
        }
    }
}

internal sealed record MesRelayCapturedRequest(
    Uri? Uri,
    HttpMethod Method,
    string? Authorization,
    string? ContentType,
    string Body);

internal sealed class MesRelayTestHttpHandler : HttpMessageHandler
{
    private readonly Func<MesRelayCapturedRequest, HttpResponseMessage> _respond;

    public MesRelayTestHttpHandler(Func<MesRelayCapturedRequest, HttpResponseMessage>? respond = null)
    {
        _respond = respond ?? (_ => Json(HttpStatusCode.OK, SuccessResponse));
    }

    public List<MesRelayCapturedRequest> Requests { get; } = [];

    public const string SuccessResponse =
        """{"httpStatusCode":200,"isSuccess":true,"backResult":{"startCode":10,"ngType":0,"ngTypeDesc":null},"errorMsg":null,"exceptionMsg":null}""";

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);
        MesRelayCapturedRequest captured = new(
            request.RequestUri,
            request.Method,
            request.Headers.Authorization?.ToString(),
            request.Content?.Headers.ContentType?.MediaType,
            body);
        Requests.Add(captured);
        return _respond(captured);
    }

    public static HttpResponseMessage Json(HttpStatusCode statusCode, string json) => new(statusCode)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}

internal sealed class MesRelayTestLogger : IAppLogger
{
    public int MaxLogEntries { get; set; } = 100;
    public event EventHandler<LogEntry>? LogEntryAdded;
    public event EventHandler? LogEntryCleared;
    public void Log(LogLevel level, string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System) { }
    public void Verbose(string message, string source = "", LogCategory category = LogCategory.System) { }
    public void Debug(string message, string source = "", LogCategory category = LogCategory.System) { }
    public void Info(string message, string source = "", LogCategory category = LogCategory.System) { }
    public void Warn(string message, string source = "", LogCategory category = LogCategory.System) { }
    public void Error(string message, string source = "", LogCategory category = LogCategory.System) { }
    public void Error(string message, Exception? exception, string source = "", LogCategory category = LogCategory.System) { }
    public void Error(Exception exception, string source = "", LogCategory category = LogCategory.System) { }
    public void Fatal(string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System) { }
    public bool IsEnabled(LogLevel level) => false;
    public IReadOnlyList<LogEntry> GetLogEntries() => [];
    public void ClearLogs() => LogEntryCleared?.Invoke(this, EventArgs.Empty);
    public Task<bool> ExportLogsAsync(string filePath, LogExportFormat format = LogExportFormat.Text) => Task.FromResult(false);
    public void Dispose() { }
}
