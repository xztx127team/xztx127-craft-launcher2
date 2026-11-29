using System.IO;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>A toolbox operation receives one user-approved root. Model arguments never select an absolute path.</summary>
internal sealed class AiToolContext(string? workspaceRoot, AiMediaTools.CaptureTarget? captureTarget = null)
{
    private readonly string? _root = string.IsNullOrWhiteSpace(workspaceRoot)
        ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
    private AiToolScope _scope = AiToolScope.Pure;

    internal AiMediaTools.CaptureTarget? CaptureTarget { get; } = captureTarget;

    internal AiToolContext ForTool(AiToolScope scope) =>
        new(scope == AiToolScope.Pure ? null : _root, scope == AiToolScope.Media ? CaptureTarget : null) { _scope = scope };

    internal string ReadPath(string relative) => Resolve(relative, write: false);

    internal string NewPath(string relative)
    {
        var path = Resolve(relative, write: true);
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("目标已存在，请指定新文件名。");
        // Callers commit using CreateNew or a non-replacing move.
        return path;
    }

    internal string ArtifactPath(string extension)
    {
        extension = extension.TrimStart('.');
        if (extension.Length is < 1 or > 12 || !extension.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("输出扩展名无效。");
        const string folder = "XCL2-AI";
        Directory.CreateDirectory(Resolve(folder, write: true));
        return NewPath(Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.{extension}"));
    }

    internal string Relative(string absolute)
    {
        if (_root == null || !Path.IsPathFullyQualified(absolute))
            throw new ArgumentException("文件必须位于本次工具的工作目录内。");
        var relative = Path.GetRelativePath(_root, absolute);
        // Also applies when enumerating a directory and translating a discovered entry.
        ValidateRelative(relative);
        return relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static void ValidateRelative(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 2048 || Path.IsPathRooted(relative))
            throw new ArgumentException("请提供相对于本次工作目录的路径。");
        if (relative.Split('/', '\\').Any(s => s != "." && AiAttachmentService.IsUnsafeComponent(s)))
            throw new ArgumentException("路径含越界、空白或 Windows 保留的名称。");
    }

    private string Resolve(string relative, bool write)
    {
        // A trailing separator is normal when a model copies a directory name from a listing.
        if (!write && !string.IsNullOrEmpty(relative) && !Path.IsPathRooted(relative))
            relative = Path.TrimEndingDirectorySeparator(relative);
        ValidateRelative(relative);
        if (_root == null || _scope == AiToolScope.Pure)
            throw new UnauthorizedAccessException("此工具没有可用的授权工作目录。");
        AiAuthorizationSnapshot.DemandCurrent();
        var config = ConfigService.Active?.Config.AiAssistant;
        if (config == null) throw new UnauthorizedAccessException("AI 设置不可用。");
        var action = write ? "create_workspace_file" : "read_workspace_file";
        var mode = AiWorkModeContext.ResolveCurrentMode(config.WorkMode);
        if (!AiWorkModePolicy.Allows(mode, action))
            throw new UnauthorizedAccessException(AiWorkModePolicy.GetDeniedMessage(mode));
        if (write && _scope is not (AiToolScope.Workspace or AiToolScope.Media))
            throw new UnauthorizedAccessException("当前工具只有读取权限。");
        // Compare to the live grants even if unrestricted disk access was enabled.
        if (!AiFileAccessService.GetApprovedRoots().Any(root =>
                string.Equals(Path.TrimEndingDirectorySeparator(root), _root, StringComparison.OrdinalIgnoreCase)))
            throw new UnauthorizedAccessException("本次工具的工作目录尚未授权或授权已撤销。");
        var path = Path.GetFullPath(relative, _root);
        if (AiCommandPermissionService.GetAccessDenial(config, action, path, mode) is { } denial)
            throw new UnauthorizedAccessException(denial);
        AiWorkspacePathPolicy.EnsureNoLinks(path);
        if (write && (path.Equals(_root, StringComparison.OrdinalIgnoreCase) ||
                AiFileAccessService.IsProtectedForWrite(path) || AiAttachmentService.IsManagedAttachmentPath(path)))
            throw new UnauthorizedAccessException("不能在这个位置创建工具输出。");
        return path;
    }
}
