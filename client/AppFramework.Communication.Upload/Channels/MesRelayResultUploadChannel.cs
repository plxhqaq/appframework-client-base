using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Communication.WebApi.MesRelay.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Service.Upload;

namespace AppFramework.Communication.Upload.Channels;

/// <summary>MES UploadData Finishwork 上传通道；调用方仍只在测试结果落库成功后调度。</summary>
public sealed class MesRelayResultUploadChannel : IResultUploadChannel
{
    private readonly IMesRelayApiClient _client;
    private readonly MesRelayTestUploadMapper _mapper;
    private readonly IConfigManager _config;

    public MesRelayResultUploadChannel(IMesRelayApiClient client, IConfigManager config)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _mapper = new MesRelayTestUploadMapper(config);
    }

    public string ChannelId => UploadChannelIds.MesRelay;

    public bool IsEnabled
    {
        get
        {
            MesRelayApiSettings settings = _config.Get<MesRelayApiSettings>();
            return MesRelayEndpointResolver.AllModuleIds.Any(moduleId =>
            {
                MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(settings, moduleId);
                return endpoint.Enabled
                    && endpoint.FinishworkEnabled
                    && !string.IsNullOrWhiteSpace(endpoint.UploadUrl);
            });
        }
    }

    public async Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(
            _config.Get<MesRelayApiSettings>(),
            payload.ModuleId);
        if (!endpoint.Enabled
            || !endpoint.FinishworkEnabled
            || string.IsNullOrWhiteSpace(endpoint.UploadUrl))
        {
            return;
        }

        MesRelayFinishworkRequest request = _mapper.Map(payload, payload.ModuleId);
        await _client.FinishworkAsync(request, payload.ModuleId, cancellationToken).ConfigureAwait(false);
    }
}
