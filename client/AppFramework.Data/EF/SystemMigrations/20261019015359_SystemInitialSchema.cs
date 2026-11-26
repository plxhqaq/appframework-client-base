using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AppFramework.Data.EF.SystemMigrations
{
    /// <inheritdoc />
    public partial class SystemInitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SysLoginSettings",
                columns: table => new
                {
                    SysLoginSettingId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RememberUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    QuitUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DefaultUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AutoLoginDefaultUser = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsAutoQuit = table.Column<bool>(type: "INTEGER", nullable: false),
                    AutoQuitSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    RememberUserDays = table.Column<int>(type: "INTEGER", nullable: false),
                    IsAllowEmptyUserName = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsAllowEmptyPassword = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SysLoginSettings", x => x.SysLoginSettingId);
                });

            migrationBuilder.CreateTable(
                name: "SysRoles",
                columns: table => new
                {
                    SysRoleId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RoleName = table.Column<string>(type: "TEXT", nullable: false),
                    RoleDescription = table.Column<string>(type: "TEXT", nullable: false),
                    CreateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RolePermissions = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SysRoles", x => x.SysRoleId);
                });

            migrationBuilder.CreateTable(
                name: "SysUsers",
                columns: table => new
                {
                    SysUserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SysRoleId = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserName = table.Column<string>(type: "TEXT", nullable: false),
                    Password = table.Column<byte[]>(type: "BLOB", nullable: false),
                    PasswordSalt = table.Column<byte[]>(type: "BLOB", nullable: false),
                    TelephoneNumber = table.Column<string>(type: "TEXT", nullable: false),
                    Email = table.Column<string>(type: "TEXT", nullable: false),
                    Avatar = table.Column<string>(type: "TEXT", nullable: false),
                    Remark = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    Gavatar = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastLoginTime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LoginTimes = table.Column<int>(type: "INTEGER", nullable: false),
                    IsEnable = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SysUsers", x => x.SysUserId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SysLoginSettings");

            migrationBuilder.DropTable(
                name: "SysRoles");

            migrationBuilder.DropTable(
                name: "SysUsers");
        }
    }
}
