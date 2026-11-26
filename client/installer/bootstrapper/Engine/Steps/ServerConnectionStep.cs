using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AppFramework.Installer.Model;
using AppFramework.Installer.Models;

namespace AppFramework.Installer.Engine.Steps;

/// <summary>
/// WriteServerConnection：把站点级服务器连接配置合并进当前用户的
/// <c>%LocalAppData%\AppFramework\{productKey}\Config\ServerConnection.json</c>。
/// <para>
/// 秘密边界：只写显式给出的字段，绝不把 API Key 写进日志/安装目录/安装包；
/// 目标目录位于每用户 LocalAppData（用户 ACL 隔离），写入后再收紧到当前用户 + SYSTEM + Administrators。
/// 未提供配置文件时视为普通安装（跳过），不报错。
/// </para>
/// </summary>
public sealed class WriteServerConnectionStep : IInstallStep
{
    private const string ConfigFileName = "ServerConnection.json";

    public string HandlesType => "WriteServerConnection";

    public void Execute(InstallContext ctx, StepDef step)
    {
        string source = ResolveSource(ctx, step);
        bool explicitPath = !string.IsNullOrWhiteSpace(ctx.Options.ServerConfigPath);
        if (!File.Exists(source))
        {
            if (explicitPath)
            {
                throw new InstallStepException($"未找到站点服务器连接配置：{source}（/SERVERCONFIG 指定）");
            }

            ctx.Logger.Info("未提供站点服务器连接配置（可选），跳过（可在应用设置页录入）。");
            return;
        }

        ServerProvisioning provisioning;
        try
        {
            provisioning = ServerProvisioning.Parse(File.ReadAllText(source));
        }
        catch (Exception ex) when (ex is FormatException or JsonException or IOException)
        {
            throw new InstallStepException($"站点服务器连接配置无效：{source} :: {ex.Message}");
        }

        if (!provisioning.HasAny)
        {
            ctx.Logger.Info("站点服务器连接配置为空（无任何字段），跳过。");
            return;
        }

        string target = ResolveTarget(ctx, step);
        string? directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        JsonObject root = ReadExisting(target);
        Apply(root, provisioning);
        EnsureCredentialPair(root, target);
        WriteAtomically(target, root);
        HardenFileAcl(ctx, target);

        ctx.Logger.Info(
            $"已写入站点服务器连接配置：{target}"
            + $"（Enabled={root["Enabled"]?.ToJsonString() ?? "未设置"}; "
            + $"AppKey={(provisioning.AppKey is null ? "保留既有" : "已配置")}; "
            + $"ApiKey={(provisioning.ApiKey is null ? "保留既有" : "已配置")}）。");
    }

    private static string ResolveSource(InstallContext ctx, StepDef step)
    {
        if (!string.IsNullOrWhiteSpace(ctx.Options.ServerConfigPath))
        {
            return Path.GetFullPath(ctx.Options.ServerConfigPath!);
        }

        if (!string.IsNullOrWhiteSpace(step.Source))
        {
            return PathResolver.ResolveToken(ctx, step.Source!);
        }

        return Path.Combine(ctx.SourceDirectory, ServerProvisioning.FileName);
    }

    private static string ResolveTarget(InstallContext ctx, StepDef step)
    {
        if (!string.IsNullOrWhiteSpace(step.Target))
        {
            string resolved = PathResolver.ResolveToken(ctx, step.Target!);
            return resolved.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? resolved
                : Path.Combine(resolved, ConfigFileName);
        }

        return Path.Combine(
            BranchPaths.LocalConfigRootFor(ctx.ProductKey),
            "Config",
            ConfigFileName);
    }

    private static JsonObject ReadExisting(string target)
    {
        if (!File.Exists(target))
        {
            return new JsonObject();
        }

        try
        {
            JsonNode? node = JsonNode.Parse(File.ReadAllText(target), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            return node as JsonObject ?? throw new FormatException("根节点不是 JSON 对象");
        }
        catch (Exception ex) when (ex is FormatException or JsonException or IOException)
        {
            // 不覆盖坏配置（可能含用户手工编辑内容）：让现场先修复或移走文件。
            throw new InstallStepException($"既有服务器连接配置无法解析，拒绝覆盖：{target} :: {ex.Message}");
        }
    }

    private static void Apply(JsonObject root, ServerProvisioning provisioning)
    {
        root["Version"] ??= 1;

        if (provisioning.Enabled.HasValue)
        {
            root["Enabled"] = provisioning.Enabled.Value;
        }
        else if (provisioning.AppKey is not null || provisioning.ApiKey is not null)
        {
            // 给出了接入凭据但没显式写 enabled：站点意图就是启用连接。
            root["Enabled"] = true;
        }

        if (provisioning.BaseUrl is not null) root["BaseUrl"] = provisioning.BaseUrl;
        if (provisioning.HubUrl is not null) root["HubUrl"] = provisioning.HubUrl;
        if (provisioning.AppKey is not null) root["AppKey"] = provisioning.AppKey;
        if (provisioning.ApiKey is not null) root["ApiKey"] = provisioning.ApiKey;
        if (provisioning.ProductKey is not null) root["ProductKey"] = provisioning.ProductKey;
        if (provisioning.HeartbeatSeconds.HasValue) root["HeartbeatSeconds"] = provisioning.HeartbeatSeconds.Value;
        if (provisioning.ReconnectSeconds.HasValue) root["ReconnectSeconds"] = provisioning.ReconnectSeconds.Value;
    }

    private static void EnsureCredentialPair(JsonObject root, string target)
    {
        string appKey = root["AppKey"]?.ToString()?.Trim() ?? string.Empty;
        string apiKey = root["ApiKey"]?.ToString()?.Trim() ?? string.Empty;
        if ((appKey.Length == 0) != (apiKey.Length == 0))
        {
            throw new InstallStepException(
                $"站点服务器连接配置必须同时提供 AppKey 与 ApiKey（否则网关保持 Disabled）：{target}");
        }
    }

    private static void WriteAtomically(string target, JsonObject root)
    {
        string json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        string temp = target + ".tmp";
        try
        {
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch (IOException)
            {
                // 清理临时文件失败不影响安装主流程
            }
        }
    }

    private static void HardenFileAcl(InstallContext ctx, string target)
    {
        try
        {
            SecurityIdentifier? currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser is null)
            {
                return;
            }

            var security = new FileSecurity();
            security.SetOwner(currentUser);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            AddFullControl(security, currentUser);
            AddFullControl(security, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
            AddFullControl(security, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
            new FileInfo(target).SetAccessControl(security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException
                                       or InvalidOperationException or IOException)
        {
            // 非 NTFS/权限受限：文件仍位于每用户 LocalAppData；不因此中断已完成的安装。
            ctx.Logger.Warn($"收紧服务器连接配置 ACL 失败（文件仍受用户配置目录隔离）：{ex.Message}");
        }
    }

    private static void AddFullControl(FileSecurity security, SecurityIdentifier identity) =>
        security.AddAccessRule(new FileSystemAccessRule(
            identity, FileSystemRights.FullControl, AccessControlType.Allow));
}
