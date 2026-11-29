using System.IO;
using System.Text.Json;

namespace XCL2.App.Services;

public sealed record SharedEditionsPaths(string Root, string Java, string Bedrock);

public static class SharedEditionsWorkspace
{
    public static SharedEditionsPaths Create(string selectedParent)
    {
        var parent = Path.GetFullPath(selectedParent);
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("请选择已经存在的父目录。");
        for (var cursor = new DirectoryInfo(parent); cursor != null; cursor = cursor.Parent)
            if ((cursor.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("请使用普通目录，不要选择符号链接或目录联接。");
        var root = Path.Combine(parent, "XCL2-Editions-" + Guid.NewGuid().ToString("N")[..8]);
        if (Directory.Exists(root) || File.Exists(root)) throw new IOException("目标已存在，请重试以使用新的目录。");
        var paths = new SharedEditionsPaths(root, Path.Combine(root, "Java", ".minecraft"), Path.Combine(root, "Bedrock"));
        Directory.CreateDirectory(paths.Java); Directory.CreateDirectory(paths.Bedrock);
        using var manifest = new FileStream(Path.Combine(root, "xcl2-editions.json"), FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(manifest, new { version = 1, java = "Java/.minecraft", bedrock = "Bedrock", sharedWorlds = false });
        return paths;
    }
}
