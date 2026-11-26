using AppFramework.Communication.Server.Compatibility;
using AppFramework.Entity.SysUserManage.Base;
using Platform.Contracts.Permissions;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// M2.1 权限清单跨仓库契约护栏：30 条客户端码必须齐备且不碰平台码，
/// 枚举名映射必须覆盖 <see cref="PermissionType"/> 全量（新增枚举成员时在此显式登记）。
/// </summary>
public sealed class ClientPermissionManifestCatalogTests
{
    private static readonly string[] IdentityMembers =
    [
        nameof(PermissionType.AddNewUser), nameof(PermissionType.EditUser), nameof(PermissionType.DeleteUser),
        nameof(PermissionType.AddNewRole), nameof(PermissionType.EditRole), nameof(PermissionType.DeleteRole),
        nameof(PermissionType.ResetPassword),
    ];

    [Fact]
    public void Manifest_DeclaresExactlyThirtyUniqueClientCodes()
    {
        string[] codes = [.. ClientPermissionManifestCatalog.Permissions.Select(static p => p.Code)];

        Assert.Equal(30, codes.Length);
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, static code => Assert.StartsWith("client.", code, StringComparison.Ordinal));
    }

    [Fact]
    public void Manifest_DoesNotDeclarePlatformIdentityCodes()
    {
        string[] platformCodes =
        [
            PermissionCatalog.IdentityUserManage,
            PermissionCatalog.IdentityRoleManage,
            PermissionCatalog.IdentityUserPasswordReset,
        ];

        Assert.DoesNotContain(
            ClientPermissionManifestCatalog.Permissions,
            p => platformCodes.Contains(p.Code, StringComparer.Ordinal));
    }

    [Fact]
    public void Manifest_EntriesAreCompleteAndSortedByTableOrder()
    {
        int expectedSort = 1000;
        foreach (var permission in ClientPermissionManifestCatalog.Permissions)
        {
            Assert.False(string.IsNullOrWhiteSpace(permission.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(permission.Group));
            Assert.False(string.IsNullOrWhiteSpace(permission.GroupLabel));
            Assert.False(string.IsNullOrWhiteSpace(permission.Description));
            Assert.Equal(expectedSort, permission.Sort);
            expectedSort += 10;
        }
    }

    [Fact]
    public void Manifest_GroupLabelsAreStable()
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = "通用操作",
            ["device"] = "设备与报警",
            ["setting"] = "设置",
            ["data"] = "数据维护",
            ["page"] = "页面访问",
            ["station"] = "接入控制",
        };

        foreach (var permission in ClientPermissionManifestCatalog.Permissions)
        {
            Assert.Equal(expected[permission.Group!], permission.GroupLabel);
        }
    }

    [Fact]
    public void TypeToCode_KeysMatchPermissionTypeMembersExactly()
    {
        Assert.Equal(
            Enum.GetNames<PermissionType>().OrderBy(static n => n, StringComparer.Ordinal),
            ClientPermissionManifestCatalog.TypeToCode.Keys.OrderBy(static n => n, StringComparer.Ordinal));
        Assert.Equal(
            ClientPermissionManifestCatalog.ExpectedPermissionTypeNames.OrderBy(static n => n, StringComparer.Ordinal),
            ClientPermissionManifestCatalog.TypeToCode.Keys.OrderBy(static n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void TypeToCode_MapsIdentityMembersToPlatformCodesAndTheRestToClientCodes()
    {
        string[] clientCodes = [.. ClientPermissionManifestCatalog.Permissions.Select(static p => p.Code)];

        foreach (var (member, code) in ClientPermissionManifestCatalog.TypeToCode)
        {
            if (IdentityMembers.Contains(member, StringComparer.Ordinal))
            {
                Assert.StartsWith("identity.", code, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains(code, clientCodes);
            }
        }

        Assert.Equal(28, ClientPermissionManifestCatalog.TypeToCode.Count - IdentityMembers.Length);
    }

    [Fact]
    public void CodeToTypes_IsInverseOfTypeToCode()
    {
        foreach (var (member, code) in ClientPermissionManifestCatalog.TypeToCode)
        {
            Assert.Contains(member, ClientPermissionManifestCatalog.CodeToTypes[code]);
        }

        Assert.Equal(ClientPermissionManifestCatalog.TypeToCode.Count,
            ClientPermissionManifestCatalog.CodeToTypes.Sum(static kv => kv.Value.Count));
    }

    [Fact]
    public void Allows_HonorsWildcardAndExactCode()
    {
        HashSet<string> granted = new([ClientPermissionManifestCatalog.ActionSave], StringComparer.Ordinal);

        Assert.True(ClientPermissionManifestCatalog.Allows(granted, nameof(PermissionType.SaveButton)));
        Assert.False(ClientPermissionManifestCatalog.Allows(granted, nameof(PermissionType.DeleteButton)));
        Assert.False(ClientPermissionManifestCatalog.Allows(null, nameof(PermissionType.SaveButton)));
        Assert.True(ClientPermissionManifestCatalog.Allows(
            new HashSet<string>([PermissionCatalog.Wildcard], StringComparer.Ordinal),
            nameof(PermissionType.ViewAbout)));
    }

    [Fact]
    public void Presets_DeclareThreeBuiltInRolesUsingOnlyManifestCodes()
    {
        HashSet<string> declared = [.. ClientPermissionManifestCatalog.Permissions.Select(static p => p.Code)];

        Assert.Equal(3, ClientPermissionManifestCatalog.Presets.Count);
        Assert.Equal(
            new[] { "admin", "engineer", "operator" },
            ClientPermissionManifestCatalog.Presets.OrderBy(static p => p.Sort).Select(static p => p.Key));

        foreach (var preset in ClientPermissionManifestCatalog.Presets)
        {
            Assert.Matches("^[a-z][a-z0-9-]{0,63}$", preset.Key);
            Assert.False(string.IsNullOrWhiteSpace(preset.Label));
            Assert.True(preset.Label.Length <= 64);
            Assert.True(preset.Description is null or { Length: <= 256 });

            IReadOnlyList<string> permissions = preset.Permissions!;
            Assert.NotEmpty(permissions);
            Assert.Equal(permissions.Count, permissions.Distinct(StringComparer.Ordinal).Count());
            Assert.All(permissions, code => Assert.Contains(code, declared, StringComparer.Ordinal));
        }

        var adminPermissions = ClientPermissionManifestCatalog.Presets
            .Single(static p => p.Key == "admin").Permissions!;
        Assert.Equal(
            declared.OrderBy(static code => code, StringComparer.Ordinal),
            adminPermissions.OrderBy(static code => code, StringComparer.Ordinal));
        Assert.Equal(declared.Count, adminPermissions.Count);

        var engineerPermissions = ClientPermissionManifestCatalog.Presets
            .Single(static p => p.Key == "engineer").Permissions!;
        Assert.DoesNotContain(ClientPermissionManifestCatalog.SettingLoginEdit, engineerPermissions, StringComparer.Ordinal);
        Assert.Equal(declared.Count - 1, engineerPermissions.Count);

        var operatorPermissions = ClientPermissionManifestCatalog.Presets
            .Single(static p => p.Key == "operator").Permissions!;
        Assert.Equal(
            new[]
            {
                ClientPermissionManifestCatalog.ActionReset,
                ClientPermissionManifestCatalog.AlarmUnlock,
            },
            operatorPermissions);
        Assert.DoesNotContain(ClientPermissionManifestCatalog.DeviceDebugOperate, operatorPermissions, StringComparer.Ordinal);
        Assert.DoesNotContain(ClientPermissionManifestCatalog.PageDeviceDebug, operatorPermissions, StringComparer.Ordinal);
    }

    [Fact]
    public void BuildReplaceRequest_SendsFullManifestAndRolePresets()
    {
        var request = ClientPermissionManifestCatalog.BuildReplaceRequest();

        Assert.Same(ClientPermissionManifestCatalog.Permissions, request.Permissions);
        Assert.Same(ClientPermissionManifestCatalog.Presets, request.Presets);
    }
}
