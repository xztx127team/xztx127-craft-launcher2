using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using XCL2.App.Models;

namespace XCL2.App.Services;

/// <summary>明确的桌面操作入口；使用当前用户权限，始终先检查操作开关和工作模式。</summary>
internal static class AiComputerControlService
{
    internal static bool IsComputerAction(string? action) => action is
        "mouse_move" or "mouse_click" or "mouse_right_click" or "key_press" or "keyboard_type" or "window_open" or "window_close";

    internal static string Execute(JsonElement request, AiWorkModeContext workMode, CancellationToken ct)
    {
        var argumentError = AiControlProtocol.ValidateAccessArguments(request);
        if (argumentError != null) return "系统：工具参数无效：" + argumentError;
        AiAuthorizationSnapshot.DemandCurrent();
        var config = ConfigService.Active?.Config.AiAssistant;
        var action = AiControlProtocol.String(request, "action");
        workMode.Demand(action);
        var denial = AiCommandPermissionService.GetAccessDenial(config, action, AiControlProtocol.String(request, "path"), workMode.EffectiveMode);
        if (denial != null) return denial;
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return "系统：电脑操作只支持 Windows，未执行。";
        try
        {
            // 此处没有 await：权限检查到 Win32 调用之间不让出 UI 线程。
            switch (action)
            {
                case "mouse_move":
                    if (!SetCursorPos(request.GetProperty("x").GetInt32(), request.GetProperty("y").GetInt32()))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    break;
                case "mouse_click":
                case "mouse_right_click":
                    if (request.TryGetProperty("x", out var x))
                    {
                        var moveDenied = AiCommandPermissionService.GetAccessDenial(config, "mouse_move", null, workMode.EffectiveMode);
                        if (moveDenied != null) return moveDenied;
                        if (!SetCursorPos(x.GetInt32(), request.GetProperty("y").GetInt32()))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                    }
                    if (action == "mouse_click") SendMouse(0x0002, 0x0004);
                    else SendMouse(0x0008, 0x0010);
                    break;
                case "key_press":
                    var text = AiControlProtocol.String(request, "key") ?? "";
                    if (!SendShortcut(text)) return "系统：请提供 Windows 键名或组合键，例如 Enter、Ctrl+C。";
                    break;
                case "keyboard_type":
                    SendText(AiControlProtocol.String(request, "content") ?? "");
                    break;
                case "window_open":
                    var path = AiControlProtocol.String(request, "path")!;
                    if (!System.IO.Path.IsPathFullyQualified(path))
                        return "系统：window_open 只接受已授权范围内的现有本地文件绝对路径。";
                    if (!AiFileAccessService.TryResolveWorkspacePath(path, false, out var resolved, out var pathError))
                        return "系统：" + pathError;
                    if (!System.IO.File.Exists(resolved))
                        return "系统：window_open 只接受已授权范围内的现有本地文件绝对路径。";
                    using (Process.Start(new ProcessStartInfo { FileName = resolved, UseShellExecute = true })) { }
                    break;
                case "window_close":
                    using (var process = Process.GetProcessById(request.GetProperty("process_id").GetInt32()))
                    {
                        if (process.Id == Environment.ProcessId) return "系统：不能通过电脑操作关闭启动器自身。";
                        if (!process.CloseMainWindow()) return "系统：该进程没有可关闭的主窗口，未强制结束进程。";
                    }
                    break;
                default: return "系统：未知电脑操作，未执行。";
            }
            return "系统：电脑操作已执行：" + action + "。";
        }
        catch (Exception ex) { return "系统：电脑操作失败：" + ex.Message; }
    }

    internal static string BuildPrompt(AiAssistantConfig? config)
    {
        var permissions = config?.CommandPermissions ?? new AiCommandPermissions();
        return "\n电脑操作权限由 AI 设置中的鼠标移动、点击、右键、键盘、打开/关闭窗口开关控制，默认关闭。"
            + "用户要求操作电脑但相应开关关闭时，请明确建议用户去 AI 设置 → Shell / 命令权限打开相应开关，不要用 Shell 或 Python 绕过。"
            + $"当前权限：鼠标移动={permissions.MouseMove}，点击={permissions.MouseClick}，右键={permissions.MouseRightClick}，键盘={permissions.Keyboard}，打开窗口={permissions.OpenWindow}，关闭窗口={permissions.CloseWindow}。"
            + "在 Build 或 Agent 模式下，已开启的桌面权限直接执行，无需再询问用户。鼠标和键盘不依赖工作目录。可请求 <<XCL2_ACCESS:{\"action\":\"mouse_move\",\"x\":100,\"y\":100}>>、mouse_click、mouse_right_click；"
            + "key_press 使用 key Windows 键名或组合键（如 Ctrl+C）；keyboard_type 使用 content 输入文本（最多 2000 字符）；window_open 使用 path 本地文件绝对路径；window_close 使用 process_id 数字。每个标记只执行一个操作。";
    }

    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputUnion Data; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput
    { public int Dx, Dy; public uint MouseData, Flags, Time; public UIntPtr ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput
    { public ushort VirtualKey, Scan; public uint Flags, Time; public UIntPtr ExtraInfo; }
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
    private static void SendMouse(uint down, uint up) => Send(new[] {
        new Input { Type = 0, Data = new InputUnion { Mouse = new MouseInput { Flags = down } } },
        new Input { Type = 0, Data = new InputUnion { Mouse = new MouseInput { Flags = up } } } });
    private static bool SendShortcut(string shortcut)
    {
        var parts = shortcut.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 5) return false;
        var keys = new List<ushort>(parts.Length);
        foreach (var part in parts)
        {
            var name = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => "ControlKey", "shift" => "ShiftKey", "alt" => "Menu",
                "win" or "windows" => "LWin", "esc" => "Escape", _ => part
            };
            if (!Enum.TryParse<System.Windows.Forms.Keys>(name, true, out var key) || !Enum.IsDefined(key)
                || (int)key is < 1 or > 254 || keys.Contains((ushort)key)) return false;
            keys.Add((ushort)key);
        }
        Input Event(ushort key, uint flags) => new() { Type = 1, Data = new InputUnion
            { Keyboard = new KeyboardInput { VirtualKey = key, Flags = flags } } };
        Send(keys.Select(key => Event(key, 0)).Concat(keys.AsEnumerable().Reverse().Select(key => Event(key, 2))).ToArray());
        return true;
    }
    private static void SendText(string text)
    {
        foreach (var character in text)
            Send(new[] {
                new Input { Type = 1, Data = new InputUnion { Keyboard = new KeyboardInput { Scan = character, Flags = 0x0004 } } },
                new Input { Type = 1, Data = new InputUnion { Keyboard = new KeyboardInput { Scan = character, Flags = 0x0006 } } } });
    }
    private static void Send(Input[] inputs)
    {
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法发送鼠标/键盘输入；目标程序的权限可能高于启动器。");
    }
}
