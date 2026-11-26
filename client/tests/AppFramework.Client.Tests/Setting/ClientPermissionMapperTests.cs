using AppFramework.Communication.Server.Compatibility;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Service.Login;
using Platform.Contracts.Permissions;

namespace AppFramework.Client.Tests.Setting;

/// <summary>
/// M2 权限映射护栏：平台权限码经 <see cref="ClientPermissionManifestCatalog"/> 翻译成客户端 <see cref="PermissionType"/>，
/// 通配符 <c>*</c> 必须是全量（含后续新增成员），未知权限码不得凭空造出客户端权限。
/// </summary>
public sealed class ClientPermissionMapperTests
{
    [Fact]
    public void Wildcard_MapsToAllPermissionTypes()
    {
        PermissionType[] mapped = [.. ClientPermissionMapper.ToPermissionTypes([PermissionCatalog.Wildcard])];

        Assert.Equal(Enum.GetValues<PermissionType>(), mapped);
    }

    [Fact]
    public void ClientCode_MapsToItsPermissionType()
    {
        Assert.Equal(
            new[] { PermissionType.SaveButton },
            ClientPermissionMapper.ToPermissionTypes([ClientPermissionManifestCatalog.ActionSave]));
    }

    [Fact]
    public void SharedIdentityCode_MapsToAllClientMembersSharingIt()
    {
        IEnumerable<PermissionType> mapped = ClientPermissionMapper.ToPermissionTypes([PermissionCatalog.IdentityUserManage]);

        Assert.Equal(
            new[] { PermissionType.AddNewUser, PermissionType.EditUser, PermissionType.DeleteUser },
            mapped.OrderBy(static p => p));
    }

    [Fact]
    public void UnknownAndDuplicateCodes_AreIgnoredAndDeduplicated()
    {
        IEnumerable<PermissionType> mapped = ClientPermissionMapper.ToPermissionTypes(
            [ClientPermissionManifestCatalog.ActionSave, "no.such.code", ClientPermissionManifestCatalog.ActionSave]);

        Assert.Equal(new[] { PermissionType.SaveButton }, mapped);
    }

    [Fact]
    public void Null_ReturnsEmpty()
    {
        Assert.Empty(ClientPermissionMapper.ToPermissionTypes(null));
    }
}
