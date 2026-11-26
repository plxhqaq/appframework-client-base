using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppFramework.Communication.Server;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Hubs;
using PlatformLicense = global::Platform.Contracts.Licensing;

namespace AppFramework.Client.Tests.Licensing;

/// <summary>
/// M6 授权改接平台模块的契约护栏：
/// <list type="bullet">
/// <item>在线校验只打 <c>POST /api/v1/client/licensing/status</c>，请求体带产品键 + 机器码，失败不抛；</item>
/// <item>快照验签只用**内置公钥**（安装包注入），响应里的 <c>TrustedKeys</c> 一律不采信（方案 D11）；</item>
/// <item>keyId 不在内置集合 → UnknownKey（调用方按 unmanaged 处理并提示升级），签名错/绑定错 → Invalid；</item>
/// <item>平台 AF4 离线码验签后核对应用键、产品键与机器码；跨应用/旧 AF3 码与手改缓存一律拒绝；</item>
/// <item>平台状态/类型字符串 → 老端枚举的映射，未知状态失败关闭为 Unlicensed。</item>
/// </list>
/// 手法：本地生成两对 P-256 测试密钥（“内置”与“攻击者”），用平台编解码器真实签名，
/// 桩 <see cref="HttpMessageHandler"/> 回平台信封，不依赖服务端与真实安装包公钥。
/// </summary>
public sealed class LicensePlatformContractTests
{
    private const string AppKey = "appframework";
    private const string ProductKey = "full-lic";
    private const string MachineCode = "0123456789ABCDEF";
    private const string OtherMachineCode = "FEDCBA9876543210";

    private static readonly DateTimeOffset Now = new(2026, 11, 16, 8, 0, 0, TimeSpan.Zero);

    /// <summary>安装包内置的公钥对（测试里模拟“只认这一把”）。</summary>
    private static readonly KeyPair Pinned = CreateKey();

    /// <summary>响应里被塞进来的攻击者公钥对（用于证明响应 TrustedKeys 不参与验签）。</summary>
    private static readonly KeyPair Attacker = CreateKey();

    // ── LicenseClient ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetStatus_PostsPlatformRequest_AndReturnsServerTime()
    {
        var server = new StubLicenseServer { Data = Response(SignSnapshot(Pinned)) };
        using var http = new HttpClient(server);
        var client = new LicenseClient(new StubGateway(), MachineCode, ProductKey, http);

        LicenseQueryResult result = await client.GetStatusAsync();

        Assert.True(result.Reachable);
        Assert.Equal(Now, result.ServerTimeUtc);
        Assert.NotNull(result.Response);
        Assert.Null(result.Message);

        RequestSnapshot request = Assert.Single(server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/api/v1/client/licensing/status", request.Path);
        Assert.Equal("Bearer m2m-test-token", request.Authorization);
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.Equal(ProductKey, body.RootElement.GetProperty("productKey").GetString());
        Assert.Equal(MachineCode, body.RootElement.GetProperty("machineCode").GetString());
    }

    [Fact]
    public async Task GetStatus_Offline_DoesNotSendRequest()
    {
        var gateway = new StubGateway { RestBaseUri = null };
        var server = new StubLicenseServer();
        using var http = new HttpClient(server);
        var client = new LicenseClient(gateway, MachineCode, ProductKey, http);

        LicenseQueryResult result = await client.GetStatusAsync();

        Assert.False(result.Reachable);
        Assert.Contains("服务器未连接", result.Message);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task GetStatus_NoAccessToken_ReturnsUnreachable()
    {
        var gateway = new StubGateway { Token = null };
        var server = new StubLicenseServer();
        using var http = new HttpClient(server);
        var client = new LicenseClient(gateway, MachineCode, ProductKey, http);

        LicenseQueryResult result = await client.GetStatusAsync();

        Assert.False(result.Reachable);
        Assert.Contains("访问令牌", result.Message);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task GetStatus_FailureEnvelope_ReturnsUnreachableWithMessage()
    {
        var server = new StubLicenseServer { FailureMessage = "授权产品不存在" };
        using var http = new HttpClient(server);
        var client = new LicenseClient(new StubGateway(), MachineCode, ProductKey, http);

        LicenseQueryResult result = await client.GetStatusAsync();

        Assert.False(result.Reachable);
        Assert.Contains("授权产品不存在", result.Message);
    }

    [Fact]
    public async Task GetStatus_Business404_KeepsServerMessageInsteadOfHttpStatus()
    {
        // 产品键未在平台建过时是 404 + 业务码 300；只报 HTTP 404 会让现场误判成网络问题
        var server = new StubLicenseServer
        {
            Status = HttpStatusCode.NotFound,
            FailureCode = 300,
            FailureMessage = "产品 torque-lic 不存在。",
        };
        using var http = new HttpClient(server);
        var client = new LicenseClient(new StubGateway(), MachineCode, ProductKey, http);

        LicenseQueryResult result = await client.GetStatusAsync();

        Assert.False(result.Reachable);
        Assert.Contains("torque-lic", result.Message);
        Assert.DoesNotContain("HTTP 404", result.Message);
    }

    // ── 在线快照验签 ──────────────────────────────────────────────────────────────

    [Fact]
    public void VerifySnapshot_AcceptsPinnedKey_EvenWhenResponseTrustedKeysOnlyHasAttackerKey()
    {
        // 内置公钥签的快照 + 响应被中间人换成“只有攻击者公钥”的 TrustedKeys：
        // 必须凭内置公钥验签通过，绝不能改成用响应里的公钥（否则明文 HTTP 下伪造即成功）
        PlatformLicense.LicenseStatusResponse response = Response(
            SignSnapshot(Pinned),
            trustedKeys: [Descriptor(Attacker)]);

        LicenseSnapshotVerification verdict = PlatformLicenseContractAdapter.VerifySnapshot(
            response, [Pinned.PublicKey], AppKey, ProductKey, MachineCode,
            out PlatformLicense.LicenseSnapshotPayload? payload, out string? error);

        Assert.Equal(LicenseSnapshotVerification.Verified, verdict);
        Assert.NotNull(payload);
        Assert.Null(error);
        Assert.Equal(Pinned.KeyId, payload!.KeyId);
        Assert.Equal(PlatformLicense.LicenseConventions.StatusActive, payload.Status);
    }

    [Fact]
    public void VerifySnapshot_AttackerKeyNotPinned_IsUnknownKey()
    {
        // 服务端换钥/或响应被整体替换：快照 keyId 不在内置集合 → 不能验、也不能锁死，按 UnknownKey 上报
        PlatformLicense.LicenseStatusResponse response = Response(
            SignSnapshot(Attacker),
            trustedKeys: [Descriptor(Attacker)]);

        LicenseSnapshotVerification verdict = PlatformLicenseContractAdapter.VerifySnapshot(
            response, [Pinned.PublicKey], AppKey, ProductKey, MachineCode,
            out PlatformLicense.LicenseSnapshotPayload? payload, out string? error);

        Assert.Equal(LicenseSnapshotVerification.UnknownKey, verdict);
        Assert.Null(payload);
        Assert.Contains(Attacker.KeyId, error);
    }

    [Fact]
    public void VerifySnapshot_PinnedKeyIdWithForgedSignature_IsInvalid()
    {
        // 攻击者知道 keyId 也没用：签名必须由内置公钥对应的私钥产生
        PlatformLicense.LicenseStatusResponse response = Response(
            SignSnapshot(Attacker, keyId: Pinned.KeyId));

        LicenseSnapshotVerification verdict = PlatformLicenseContractAdapter.VerifySnapshot(
            response, [Pinned.PublicKey], AppKey, ProductKey, MachineCode,
            out _, out string? error);

        Assert.Equal(LicenseSnapshotVerification.Invalid, verdict);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("other-app", ProductKey, MachineCode)]
    [InlineData(AppKey, "full", MachineCode)]
    [InlineData(AppKey, ProductKey, OtherMachineCode)]
    public void VerifySnapshot_BindingMismatch_IsInvalid(string appKey, string productKey, string machineCode)
    {
        // 签名是真的，但快照绑定的应用/产品/机器码与本机不符：这类快照不能拿来判定本机授权
        PlatformLicense.LicenseStatusResponse response = Response(
            SignSnapshot(Pinned, appKey: appKey, productKey: productKey, machineCode: machineCode));

        LicenseSnapshotVerification verdict = PlatformLicenseContractAdapter.VerifySnapshot(
            response, [Pinned.PublicKey], AppKey, ProductKey, MachineCode,
            out _, out _);

        Assert.Equal(LicenseSnapshotVerification.Invalid, verdict);
    }

    [Fact]
    public void VerifySnapshot_NoSnapshot_IsMissing()
    {
        LicenseSnapshotVerification verdict = PlatformLicenseContractAdapter.VerifySnapshot(
            Response(null), [Pinned.PublicKey], AppKey, ProductKey, MachineCode, out _, out _);

        Assert.Equal(LicenseSnapshotVerification.Missing, verdict);
    }

    [Fact]
    public void VerifySnapshot_NoPinnedKeys_IsUnknownKey()
    {
        LicenseSnapshotVerification verdict = PlatformLicenseContractAdapter.VerifySnapshot(
            Response(SignSnapshot(Pinned)), [], AppKey, ProductKey, MachineCode, out _, out _);

        Assert.Equal(LicenseSnapshotVerification.UnknownKey, verdict);
    }

    [Fact]
    public void TryVerifySnapshotToken_CachedTokenTampered_IsRejected()
    {
        // 缓存里只存原文：手改一个字符即验签失败（HMAC 之外的第二道门）
        string token = SignSnapshot(Pinned);
        char[] chars = [.. token];
        chars[10] = chars[10] == 'A' ? 'B' : 'A';
        string tampered = new(chars);

        Assert.True(PlatformLicenseContractAdapter.TryVerifySnapshotToken(
            token, [Pinned.PublicKey], AppKey, ProductKey, MachineCode, out _, out _));
        Assert.False(PlatformLicenseContractAdapter.TryVerifySnapshotToken(
            tampered, [Pinned.PublicKey], AppKey, ProductKey, MachineCode, out _, out _));
    }

    // ── 离线授权码 ────────────────────────────────────────────────────────────────

    [Fact]
    public void VerifyOfflineCode_AcceptsMatchingProductAndMachine()
    {
        string code = OfflineCode(ProductKey, MachineCode);

        bool ok = PlatformLicenseContractAdapter.TryVerifyOfflineCode(
            code, [Pinned.PublicKey], ProductKey, AppKey, MachineCode,
            out PlatformLicense.OfflineLicenseCodeContent? content, out string? error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.NotNull(content);
        Assert.Equal(ProductKey, content!.ProductKey);
        Assert.Equal(MachineCode, content.MachineCode);
        Assert.Equal(PlatformLicense.LicenseConventions.KindOfficial, content.Kind);
        Assert.Equal(7, content.GraceDays);
        Assert.Equal(code, content.RawCode);
    }

    [Fact]
    public void VerifyOfflineCode_CrossMachine_IsRejected_ButKeepsParsedContent()
    {
        // 离线码唯一的绑定手段就是机器码：拷到另一台机必须拒绝，同时保留解析结果供界面展示“码属于哪台机”
        string code = OfflineCode(ProductKey, OtherMachineCode);

        bool ok = PlatformLicenseContractAdapter.TryVerifyOfflineCode(
            code, [Pinned.PublicKey], ProductKey, AppKey, MachineCode,
            out PlatformLicense.OfflineLicenseCodeContent? content, out string? error);

        Assert.False(ok);
        Assert.NotNull(content);
        Assert.Equal(OtherMachineCode, content!.MachineCode);
        Assert.Contains("机器码", error);
    }

    [Fact]
    public void VerifyOfflineCode_WrongProduct_IsRejected()
    {
        // AF4 把应用键与产品键写进码里：同一台机在不同产品/不同应用的离线码不能混用
        string code = OfflineCode("other-product", MachineCode);

        bool ok = PlatformLicenseContractAdapter.TryVerifyOfflineCode(
            code, [Pinned.PublicKey], ProductKey, AppKey, MachineCode, out _, out string? error);

        Assert.False(ok);
        Assert.Contains("产品", error);
    }

    [Fact]
    public void VerifyOfflineCode_CrossApp_IsRejected_ButKeepsParsedContent()
    {
        // 同机不同应用各有一份授权：应用 A 的离线码在应用 B 必须拒绝
        string code = OfflineCode(ProductKey, MachineCode, appKey: "other-app");

        bool ok = PlatformLicenseContractAdapter.TryVerifyOfflineCode(
            code, [Pinned.PublicKey], ProductKey, AppKey, MachineCode,
            out PlatformLicense.OfflineLicenseCodeContent? content, out string? error);

        Assert.False(ok);
        Assert.NotNull(content);
        Assert.Equal("other-app", content!.AppKey);
        Assert.Contains("应用", error);
    }

    [Fact]
    public void VerifyOfflineCode_LegacyAf2OrGarbage_IsRejectedWithoutContent()
    {
        // 旧平台 AF2 码与随意文本都不可解析：平台编解码器只认 AF4
        Assert.False(PlatformLicenseContractAdapter.TryVerifyOfflineCode(
            "AF2" + new string('A', 120), [Pinned.PublicKey], ProductKey, AppKey, MachineCode, out _, out _));
        Assert.False(PlatformLicenseContractAdapter.TryVerifyOfflineCode(
            "not-a-license", [Pinned.PublicKey], ProductKey, AppKey, MachineCode,
            out PlatformLicense.OfflineLicenseCodeContent? content, out _));
        Assert.Null(content);
    }

    [Fact]
    public void VerifyOfflineCode_ForgedSignature_IsRejected()
    {
        string genuine = OfflineCode(ProductKey, MachineCode);
        char[] chars = [.. genuine];
        chars[^5] = chars[^5] == 'A' ? 'B' : 'A';

        Assert.False(PlatformLicenseContractAdapter.TryVerifyOfflineCode(
            new string(chars), [Pinned.PublicKey], ProductKey, AppKey, MachineCode, out _, out _));
    }

    [Theory]
    [InlineData("0123456789ABCDEF", true)]
    [InlineData("0123456789abcdef", true)]
    [InlineData("0123-4567-89AB-CDEF", true)]
    [InlineData("FEDCBA9876543210", false)]
    public void MachinesMatch_ToleratesCaseAndSeparators_ButNotDifferentMachines(string candidate, bool expected)
    {
        Assert.Equal(expected, PlatformLicenseContractAdapter.MachinesMatch(candidate, MachineCode));
    }

    // ── 状态/类型映射 ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(PlatformLicense.LicenseConventions.StatusActive, LicenseStatusKind.Active)]
    [InlineData(PlatformLicense.LicenseConventions.StatusExpired, LicenseStatusKind.Expired)]
    [InlineData(PlatformLicense.LicenseConventions.StatusRevoked, LicenseStatusKind.Revoked)]
    [InlineData(PlatformLicense.LicenseConventions.StatusUnlicensed, LicenseStatusKind.Unlicensed)]
    [InlineData(PlatformLicense.LicenseConventions.StatusUnmanaged, LicenseStatusKind.Unmanaged)]
    [InlineData("suspended", LicenseStatusKind.Unlicensed)]
    [InlineData("something-new", LicenseStatusKind.Unlicensed)]
    [InlineData(null, LicenseStatusKind.Unlicensed)]
    public void MapStatus_MapsKnownValues_AndFailsClosedToUnlicensed(string? status, LicenseStatusKind expected)
    {
        Assert.Equal(expected, PlatformLicenseContractAdapter.MapStatus(status));
    }

    [Theory]
    [InlineData("trial", LicenseKind.Trial)]
    [InlineData("official", LicenseKind.Official)]
    [InlineData("enterprise", null)]
    [InlineData(null, null)]
    public void MapKind_MapsKnownValues_AndUnknownToNull(string? kind, LicenseKind? expected)
    {
        Assert.Equal(expected, PlatformLicenseContractAdapter.MapKind(kind));
    }

    // ── 夹具 ──────────────────────────────────────────────────────────────────────

    private static string SignSnapshot(
        KeyPair key,
        string? keyId = null,
        string appKey = AppKey,
        string productKey = ProductKey,
        string machineCode = MachineCode,
        string kind = PlatformLicense.LicenseConventions.KindOfficial,
        string status = PlatformLicense.LicenseConventions.StatusActive)
    {
        var payload = new PlatformLicense.LicenseSnapshotPayload(
            appKey,
            productKey,
            machineCode,
            machineCode,
            kind,
            status,
            Now.AddDays(-30),
            Now.AddDays(60),
            GraceDays: 7,
            ServerTime: Now,
            LicenseNo: "LN-001",
            KeyId: keyId ?? key.KeyId);

        return PlatformLicense.LicenseSnapshotCodec.Sign(payload, key.Private);
    }

    private static PlatformLicense.LicenseStatusResponse Response(
        string? snapshot,
        string status = PlatformLicense.LicenseConventions.StatusActive,
        IReadOnlyList<PlatformLicense.LicenseKeyDescriptorDto>? trustedKeys = null,
        string appKey = AppKey,
        string productKey = ProductKey,
        string machineCode = MachineCode,
        string kind = PlatformLicense.LicenseConventions.KindOfficial) =>
        new(
            appKey,
            productKey,
            machineCode,
            status,
            kind,
            Now.AddDays(-30),
            Now.AddDays(60),
            GraceDays: 7,
            ServerTime: Now,
            LicenseNo: "LN-001",
            KeyId: Pinned.KeyId,
            Snapshot: snapshot,
            TrustedKeys: trustedKeys ?? []);

    private static PlatformLicense.LicenseKeyDescriptorDto Descriptor(KeyPair key) =>
        new(
            key.KeyId,
            PlatformLicense.LicenseConventions.SignatureAlgorithm,
            key.PublicKey,
            PlatformLicense.LicenseCryptography.ComputeFingerprint(key.PublicKey),
            PlatformLicense.LicenseConventions.SigningKeyActive);

    private static string OfflineCode(string productKey, string machineCode, string appKey = AppKey) =>
        PlatformLicense.OfflineLicenseCodec.Encode(
            appKey,
            productKey,
            machineCode,
            PlatformLicense.LicenseConventions.KindOfficial,
            Now.AddDays(-1),
            Now.AddDays(60),
            graceDays: 7,
            Pinned.Private,
            licenseNo: "LN-002");

    private static KeyPair CreateKey()
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicKey = PlatformLicense.LicenseCryptography.ExportPublicKeySpkiBase64(ecdsa);
        return new KeyPair(
            Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey()),
            publicKey,
            PlatformLicense.LicenseCryptography.ComputeKeyId(publicKey));
    }

    private sealed record KeyPair(string Private, string PublicKey, string KeyId);

    /// <summary>请求快照：验证方法/路径/鉴权与请求体形状。</summary>
    private sealed record RequestSnapshot(string Method, string Path, string? Authorization, string? Body);

    /// <summary>只提供授权客户端所需两面的网关桩：REST 基地址与 M2M 令牌。</summary>
    private sealed class StubGateway : IServerGateway
    {
        public Uri? RestBaseUri { get; set; } = new("http://127.0.0.1:9");

        public string? Token { get; set; } = "m2m-test-token";

        public ServerConnectionState State => ServerConnectionState.Online;

        public bool IsOnline => true;

        public DeviceOnlineStatus StationStatus { get; set; } = DeviceOnlineStatus.Online;

        public Guid? ServerInstallationId => null;

        public Guid? ServerNodeId => null;

        public PermissionManifestStatus PermissionManifestStatus =>
            AppFramework.Communication.Server.PermissionManifestStatus.Unknown;

        public int? PermissionManifestErrorCode => null;

        public string DeviceName => "test-device";

        public bool IsSingleLoginAvailable => false;

        public IObservable<ServerConnectionState> ObserveState() => throw new NotSupportedException();

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ReconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Token);

        public Task<SingleLoginSessionInfo?> SignInWithPasswordAsync(string userName, string password, CancellationToken cancellationToken = default) =>
            Task.FromResult<SingleLoginSessionInfo?>(null);

        public Task<SingleLoginSessionInfo?> RedeemSingleLoginKeyAsync(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public event Action<ConfigPushCommand>? PushConfigReceived
        {
            add { }
            remove { }
        }

        public event Action<RestartCommand>? RestartReceived
        {
            add { }
            remove { }
        }

        public Task<string?> BeginQrLoginAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SingleLoginSessionInfo?> WaitForQrLoginAsync(string payload, int timeoutSeconds, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CancelQrLoginAsync(string payload, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public event Action<LicenseChangedCommand>? LicenseChangedReceived
        {
            add { }
            remove { }
        }

        public event Action<InstallationDisabledCommand>? InstallationDisabledReceived;

        public event Action<NodeDisabledCommand>? NodeDisabledReceived;

        public event Action<UserSessionRevokedCommand>? UserSessionRevokedReceived;

        public event Action<ReleasePublishedCommand>? ReleasePublishedReceived;

        public event Action<DocumentChangedCommand>? DocumentChangedReceived;

        public event Action<PermissionManifestChangedCommand>? PermissionManifestChangedReceived;

        public Task ReportStationStateAsync(DeviceOnlineStatus status, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ReportConfigPushAckAsync(ConfigPushAck ack, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    /// <summary>桩平台授权端点：回 <c>{isSuccess, code, message, data, traceId}</c> 信封并记录请求形状。</summary>
    private sealed class StubLicenseServer : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public object? Data { get; set; }

        public string? FailureMessage { get; set; }

        /// <summary>失败信封的 HTTP 状态（平台业务失败会映射成 404/403 等）。</summary>
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        /// <summary>失败信封里的平台业务码（如 300 产品不存在）。</summary>
        public int FailureCode { get; set; } = 40000;

        public List<RequestSnapshot> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add(new RequestSnapshot(
                request.Method.Method,
                request.RequestUri!.AbsolutePath,
                request.Headers.Authorization?.ToString(),
                body));

            if (request.RequestUri.AbsolutePath != "/api/v1/client/licensing/status")
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            object payload = FailureMessage is not null
                ? new { isSuccess = false, code = FailureCode, message = FailureMessage, data = (object?)null, traceId = (string?)null }
                : new { isSuccess = true, code = 0, message = (string?)null, data = Data, traceId = (string?)null };

            return new HttpResponseMessage(FailureMessage is null ? HttpStatusCode.OK : Status)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json"),
            };
        }
    }
}
