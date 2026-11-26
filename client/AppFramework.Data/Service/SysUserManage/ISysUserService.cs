using AppFramework.Data.Service.Base;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Dto;

namespace AppFramework.Data.Service.SysUserManage
{
    public interface ISysUserService
    {
        /// <summary>
        /// 验证用户登录
        /// </summary>
        /// <param name="userName"></param>
        /// <param name="password"></param>
        /// <param name="sysUserDto"></param>
        /// <returns></returns>
        public ServiceOperateResult<bool> VerifySysUser(string userName, string password, out SysUserDto? sysUserDto);

        /// <summary>
        /// 批量插入用户
        /// </summary>
        /// <param name="sysUsers"></param>
        /// <returns></returns>
        public ServiceOperateResult<int> InsertSysUsers(List<SysUserDto> sysUsers);

        /// <summary>
        /// 批量更新用户
        /// </summary>
        /// <param name="sysUser"></param>
        /// <returns></returns>
        public ServiceOperateResult<int> UpdateSysUsers(List<SysUserDto> sysUsers);

        /// <summary>
        /// 批量删除用户
        /// </summary>
        /// <param name="sysUsers"></param>
        /// <returns></returns>
        public ServiceOperateResult<int> DeleteSysUsers(List<SysUserDto> sysUsers);

        /// <summary>
        /// 条件查询所有用户
        /// </summary>
        /// <returns></returns>
        public ServiceOperateResult<List<SysUserDto>> QuerySysUsers(string? UserName = null, SysRole? sysRole = null);

        /// <summary>
        /// 查询所有无密码的用户
        /// </summary>
        /// <returns></returns>
        public ServiceOperateResult<List<SysUserDto>> QueryNoPasswordSysUsers();

        /// <summary>
        /// 批量插入角色
        /// </summary>
        /// <param name="sysRoles"></param>
        /// <returns></returns>
        public ServiceOperateResult<int> InsertSysRoles(List<SysRole> sysRoles);

        /// <summary>
        /// 批量更新角色
        /// </summary>
        /// <param name="sysRoles"></param>
        /// <returns></returns>
        public ServiceOperateResult<int> UpdateSysRoles(List<SysRole> sysRoles);

        /// <summary>
        /// 批量删除角色
        /// </summary>
        /// <param name="sysRoles"></param>
        /// <returns></returns>
        public ServiceOperateResult<int> DeleteSysRoles(List<SysRole> sysRoles);

        /// <summary>
        /// 查询所有角色
        /// </summary>
        /// <returns></returns>
        public ServiceOperateResult<List<SysRole>> QuerySysRoles();

        /// <summary>
        /// 查询登录设置
        /// </summary>
        /// <returns></returns>
        public ServiceOperateResult<SysLoginSettingDto> QuerySysLoginSetting();

        /// <summary>
        /// 更新登录设置
        /// </summary>
        /// <param name="sysLoginSetting"></param>
        /// <returns></returns>
        public ServiceOperateResult<int> UpdateSysLoginSetting(SysLoginSettingDto sysLoginSetting);

        /// <summary>
        /// 判断角色是否正在使用
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        public ServiceOperateResult<bool> IsSysRoleUsing(string? roleName);
    }
}
