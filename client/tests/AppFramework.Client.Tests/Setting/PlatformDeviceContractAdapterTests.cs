using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Hubs;
using Platform.Contracts.Devices;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// M3 设备 Hub 契约适配护栏：旧门面 DTO（枚举/字段名/字符串事件载荷）与平台契约
/// （字符串词表/记录载荷）之间的转换必须逐字段等价，避免平台升级后旧业务层拿到错位数据。
/// </summary>
public sealed class PlatformDeviceContractAdapterTests
{
    private static readonly Guid InstallGuid = Guid.Parse("0f0e0d0c-0b0a-4908-8706-050403020100");

    [Fact]
    public void ToRegistration_PreservesIdentityElements()
    {
        var identity = new DeviceIdentity(InstallGuid, "SMBIOS-UUID", "DISK-SERIAL", "AABBCCDDEEFF", "1.2.3.4");

        DeviceRegistrationRequest request = PlatformDeviceContractAdapter.ToRegistration(
            identity, "DESKTOP-01", "10.1.17.50", "torque", 15, "扭力1号机");

        Assert.Equal(InstallGuid, request.Identity.InstallGuid);
        Assert.Equal("SMBIOS-UUID", request.Identity.SmbiosUuid);
        Assert.Equal("DISK-SERIAL", request.Identity.SystemDiskSerial);
        Assert.Equal("AABBCCDDEEFF", request.Identity.MacAddress);
        Assert.Equal("1.2.3.4", request.Identity.FrameworkVersion);
        Assert.Equal("DESKTOP-01", request.DisplayName);
        Assert.Equal("10.1.17.50", request.IpAddress);
        Assert.Equal("torque", request.Branch);
        Assert.Equal(15, request.HeartbeatSeconds);
        Assert.Equal("扭力1号机", request.CustomName);
    }

    [Theory]
    [InlineData(DeviceOnlineStatus.Online, "online")]
    [InlineData(DeviceOnlineStatus.Idle, "idle")]
    [InlineData(DeviceOnlineStatus.Offline, "offline")]
    public void ToHeartbeatStatus_UsesPlatformVocabulary(DeviceOnlineStatus status, string expected)
    {
        Assert.Equal(expected, PlatformDeviceContractAdapter.ToHeartbeatStatus(status));
    }

    [Fact]
    public void ToHeartbeat_UsesNoAlarm_AndKeepsTimestamp()
    {
        DateTimeOffset timestamp = DateTimeOffset.UtcNow;

        DeviceHeartbeatRequest heartbeat = PlatformDeviceContractAdapter.ToHeartbeat(DeviceOnlineStatus.Idle, timestamp);

        Assert.Equal("idle", heartbeat.Status);
        Assert.Equal(DeviceAlarmLevels.None, heartbeat.AlarmLevel);
        Assert.Null(heartbeat.AlarmMessage);
        Assert.Equal(timestamp, heartbeat.Timestamp);
    }

    [Theory]
    [InlineData(DeviceOnlineStatus.Idle, "idle")]
    [InlineData(DeviceOnlineStatus.Online, "online")]
    [InlineData(DeviceOnlineStatus.Offline, "online")]
    public void ToStationState_UsesIdleOrOnline(DeviceOnlineStatus status, string expected)
    {
        // 平台工位词表只有 idle/online；离线由心跳超时表达，Offline 归一到 online。
        Assert.Equal(expected, PlatformDeviceContractAdapter.ToStationState(status).State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ToAck_MapsSuccessToSucceeded(bool success)
    {
        Guid backupId = Guid.NewGuid();

        DeviceConfigPushAck ack = PlatformDeviceContractAdapter.ToAck(new ConfigPushAck(backupId, success, "msg"));

        Assert.Equal(backupId, ack.BackupId);
        Assert.Equal(success, ack.Succeeded);
        Assert.Equal("msg", ack.Message);
    }

    [Theory]
    [InlineData("config", BackupPayloadKind.Config)]
    [InlineData("profile", BackupPayloadKind.Profile)]
    [InlineData("PROFILE", BackupPayloadKind.Profile)]
    [InlineData("unknown", BackupPayloadKind.Config)]
    [InlineData(null, BackupPayloadKind.Config)]
    public void ToPayloadKind_MapsPlatformVocabulary(string? kind, BackupPayloadKind expected)
    {
        Assert.Equal(expected, PlatformDeviceContractAdapter.ToPayloadKind(kind));
    }

    [Fact]
    public void ToPushCommand_PreservesAllPayloadFields()
    {
        Guid backupId = Guid.NewGuid();
        var push = new DeviceConfigPush(backupId, DeviceConfigKinds.Profile, "{\"a\":1}", "http://host/file", "sha256", true, "hipot");

        ConfigPushCommand command = PlatformDeviceContractAdapter.ToPushCommand(push);

        Assert.Equal(backupId, command.BackupId);
        Assert.Equal(BackupPayloadKind.Profile, command.Kind);
        Assert.Equal("{\"a\":1}", command.PayloadJson);
        Assert.Equal("http://host/file", command.DownloadUrl);
        Assert.Equal("sha256", command.Sha256);
        Assert.True(command.RestartAfterApply);
        Assert.Equal("hipot", command.Branch);
    }

    [Fact]
    public void ToRestartCommand_PreservesReason()
    {
        Assert.Equal("升级", PlatformDeviceContractAdapter.ToRestartCommand(new DeviceRestart("升级")).Reason);
        Assert.Null(PlatformDeviceContractAdapter.ToRestartCommand(new DeviceRestart()).Reason);
    }

    [Fact]
    public void Options_HubUrlFallback_UsesPlatformDeviceHubPath()
    {
        ServerClientOptions options = ServerClientOptions.From(new ServerConnectionSettings
        {
            BaseUrl = "http://10.1.17.221:8082",
            HubUrl = string.Empty,
        });

        Assert.Equal($"http://10.1.17.221:8082{DeviceHubPaths.Root}", options.HubUri!.ToString());
    }

    // W3 广播三件套：适配层必须字段直通，回拉判定（check/manifest/令牌交换）在消费方，不在这里。

    [Fact]
    public void ToReleasePublished_PreservesAllFields()
    {
        ReleasePublishedCommand command = PlatformDeviceContractAdapter.ToReleasePublished(
            new ReleasePublishedNotification("app-torque", "stable", "9.1.0"));

        Assert.Equal("app-torque", command.AppKey);
        Assert.Equal("stable", command.ChannelKey);
        Assert.Equal("9.1.0", command.Version);
    }

    [Fact]
    public void ToDocumentChanged_PreservesAllFields()
    {
        DocumentChangedCommand command = PlatformDeviceContractAdapter.ToDocumentChanged(
            new DocumentChangedNotification("app-torque", "manuals"));

        Assert.Equal("app-torque", command.AppKey);
        Assert.Equal("manuals", command.CollectionKey);
    }

    [Fact]
    public void ToPermissionManifestChanged_PreservesAllFields()
    {
        DateTimeOffset occurredAt = DateTimeOffset.UtcNow;

        PermissionManifestChangedCommand locked = PlatformDeviceContractAdapter.ToPermissionManifestChanged(
            new PermissionManifestChangedNotification("app-torque", true, occurredAt));
        PermissionManifestChangedCommand unlocked = PlatformDeviceContractAdapter.ToPermissionManifestChanged(
            new PermissionManifestChangedNotification("app-torque", false, occurredAt));

        Assert.Equal("app-torque", locked.AppKey);
        Assert.True(locked.Locked);
        Assert.False(unlocked.Locked);
        Assert.Equal(occurredAt, locked.OccurredAt);
    }
}
