using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>
/// A fresh, deliberately limited view of the local environment for each model request.
/// Never enumerate or upload the complete process environment: it may contain API keys,
/// tokens, account information, private paths, and values controlled by other programs.
/// </summary>
public static class AiEnvironmentSnapshot
{
    public static string Capture(AiWorkMode mode)
    {
        var text = new StringBuilder("【实时环境信息——每次模型请求重新读取】\n");
        try
        {
            text.Append("本地时间：").Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
            text.Append("；时区：").Append(TimeZoneInfo.Local.Id);
            text.Append("\n系统：").Append(RuntimeInformation.OSDescription);
            text.Append("；系统架构：").Append(RuntimeInformation.OSArchitecture);
            text.Append("；进程架构：").Append(RuntimeInformation.ProcessArchitecture);
            text.Append("；CPU 逻辑处理器：").Append(Environment.ProcessorCount);
            text.Append("；界面区域：").Append(CultureInfo.CurrentUICulture.Name);

            // These are read *now*, not cached at startup. Only narrow, non-sensitive values
            // are exposed and values are validated to prevent environment-sourced prompt injection.
            AddSafeVariable(text, "OS");
            AddSafeVariable(text, "PROCESSOR_ARCHITECTURE");
            AddSafeVariable(text, "NUMBER_OF_PROCESSORS");
            // PATH/JAVA_HOME may expose a username or private workspace path. Report only
            // presence; a detailed value requires an appropriate, explicitly authorized tool.
            AddPresence(text, "JAVA_HOME");
            AddPresence(text, "PATH");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
            or System.Security.SecurityException or NotSupportedException)
        {
            text.Append("\n部分环境信息暂时无法读取；不要猜测缺失的内容。");
        }
        text.Append("\n此快照仅包含安全白名单信息，不包含完整环境变量、磁盘内容、凭据或权限授权；")
            .Append("它不能替代实际工具返回结果。每次回复前以最新快照和当前工作模式为准，不要沿用旧轮次的环境推测。");
        if (AiWorkModePolicy.Normalize(mode) == AiWorkMode.Chat)
            text.Append("纯聊天模式不能据此访问文件、运行命令或调用执行工具。");
        else
            text.Append("需要更多环境数据时，只能使用当前模式允许且已授权的工具，严禁获取或外传密钥、令牌和其他敏感变量。");
        return text.ToString();
    }

    private static void AddSafeVariable(StringBuilder text, string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(value)) return;
        // Values are untrusted. A strict ASCII allowlist both bounds disclosure
        // and prevents newlines, markup or text instructions entering a system prompt.
        if (value.Length > 32 || !value.All(c => c is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.' or '-'))
            return;
        text.Append("\n环境变量 ").Append(name).Append("=").Append(value);
    }

    private static void AddPresence(StringBuilder text, string name)
    {
        text.Append("\n环境变量 ").Append(name).Append("：")
            .Append(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)) ? "未设置" : "已设置（值已隐藏）");
    }
}
