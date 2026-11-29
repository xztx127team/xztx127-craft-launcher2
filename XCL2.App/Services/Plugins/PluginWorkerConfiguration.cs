using System.IO;
using XCL2.App.Models;

namespace XCL2.App.Services.Plugins;

/// <summary>Validated startup data only; parsing it cannot load a plugin or inspect launcher account files.</summary>
internal sealed record PluginWorkerConfiguration(string EntryPath, string DataDirectory, string MetadataJson,
    string PipeName, string SessionToken, int ParentProcessId, PluginExecutionMode ExecutionMode)
{
    internal static PluginWorkerConfiguration Read(Func<string, string?> read)
    {
        string Required(string key, int maximum = 32767)
        {
            var value = read(key);
            if (string.IsNullOrWhiteSpace(value) || value.Length > maximum || value.Contains('\0'))
                throw new InvalidDataException("插件工作进程缺少有效的启动字段：" + key);
            return value;
        }
        string FullPath(string key)
        {
            var value = Required(key);
            if (value.Any(char.IsControl) || !Path.IsPathFullyQualified(value))
                throw new InvalidDataException("插件工作进程路径必须为完整路径：" + key);
            return Path.GetFullPath(value);
        }
        var entry = FullPath("XCL2_PLUGIN_ENTRY");
        if (!Path.GetExtension(entry).Equals(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("插件 DLL 工作进程只接受 DLL 入口。");
        var data = FullPath("XCL2_PLUGIN_DATA_DIR");
        if (!int.TryParse(Required("XCL2_PLUGIN_PARENT_PID", 12), out var parent) || parent <= 0)
            throw new InvalidDataException("插件宿主进程标识无效。");
        var modeText = read("XCL2_PLUGIN_EXECUTION_MODE");
        var mode = PluginExecutionMode.Sandbox;
        if (modeText != null && (!Enum.TryParse(modeText, ignoreCase: false, out mode) || !Enum.IsDefined(mode)))
            throw new InvalidDataException("插件运行模式无效，未改用普通进程。");
        PluginExecutionPolicy.DemandSupportedMode(mode);
        var token = read("XCL2_PLUGIN_SESSION_TOKEN") ?? read("XCL2_PLUGIN_TOKEN");
        if (token is not { Length: 64 } || !token.All(Uri.IsHexDigit))
            throw new InvalidDataException("插件通信令牌无效。");
        return new(entry, data, Required("XCL2_PLUGIN_METADATA"), Required("XCL2_PLUGIN_PIPE", 200),
            token, parent, mode);
    }
}
