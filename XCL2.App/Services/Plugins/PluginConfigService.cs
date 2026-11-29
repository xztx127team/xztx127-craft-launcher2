using System.IO;
using System.Text.Json;

namespace XCL2.App.Services.Plugins;

/// <summary>
/// 单个插件的配置读写：本质是落盘在
/// %AppData%/XCL2/Plugins/config/{PluginId}.json 的一份 string-&gt;JsonElement 字典，
/// 插件用 Get&lt;T&gt;/Set 存取任意可 JSON 序列化的值，不需要自己定义配置文件格式、
/// 也不需要自己处理"文件不存在""JSON 损坏"这些边界情况——这里已经统一兜底成
/// "读不到就当空配置，不会抛异常炸掉整个插件加载流程"。
///
/// 每个插件拿到的实例只认自己那一份文件（由 PluginManager 按 Id 各自创建）。
/// 工作进程通过宿主 broker 读写配置，不接收启动器配置文件路径。
/// 文件系统边界由实际运行模式决定；默认模式使用 AppContainer。
/// </summary>
public sealed class PluginConfigService
{
    private readonly string _filePath;
    private readonly string _mirrorPath;
    private string _previousLocal = "{}", _previousDisk = "{}";
    private bool _recoverPrimary;
    private readonly Dictionary<string, JsonElement> _values;
    private readonly PluginRemoteClient? _remote;
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions SerializeOptions = new() { WriteIndented = true };

    internal PluginConfigService(string filePath)
    {
        _filePath = filePath;
        _mirrorPath = Path.Combine(AppContext.BaseDirectory, "XCL2", "Json", "Plugins", Path.GetFileName(filePath));
        _values = new();
        foreach (var candidate in SettingsFileCopies.Candidates(filePath, _mirrorPath))
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                var text = File.ReadAllText(candidate);
                _values = Parse(text);
                _previousLocal = JsonSerializer.Serialize(_values, SerializeOptions);
                _previousDisk = text;
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                if (candidate == filePath) _recoverPrimary = true;
                ErrorPresenter.LogFallback($"读取插件配置副本失败：{candidate}", ex);
            }
        }
    }

    internal PluginConfigService(PluginRemoteClient remote)
    {
        _remote = remote;
        _filePath = _mirrorPath = "";
        _values = new();
    }

    private static Dictionary<string, JsonElement> Parse(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? throw new JsonException("Invalid plugin settings.");

    private static bool IsValid(string json)
    {
        try { Parse(json); return true; }
        catch (JsonException) { return false; }
    }

    /// <summary>读取一个配置项，key 不存在或者反序列化失败时返回 fallback，
    /// 不抛异常——插件不需要为"第一次运行、配置文件还没任何内容"这种正常情况
    /// 专门写 try/catch。</summary>
    public T Get<T>(string key, T fallback)
    {
        var values = Snapshot();
        if (!values.TryGetValue(key, out var element)) return fallback;
        try
        {
            return element.Deserialize<T>() ?? fallback;
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>写入一个配置项并立即落盘。落盘是同步的、按整份文件重写，配置文件通常很小，
    /// 不需要为此做增量写入或者异步优化。</summary>
    public void Set<T>(string key, T value)
    {
        if (_remote != null) { _remote.Request<bool>("config.set", new { key, value }); return; }
        lock (_gate)
        {
            var existed = _values.TryGetValue(key, out var previous);
            _values[key] = JsonSerializer.SerializeToElement(value);
            try { Save(); }
            catch
            {
                if (existed) _values[key] = previous;
                else _values.Remove(key);
                throw;
            }
        }
    }

    /// <summary>删除一个配置项并落盘；key 不存在时静默忽略。</summary>
    public void Remove(string key)
    {
        if (_remote != null) { _remote.Request<bool>("config.remove", new { key }); return; }
        lock (_gate)
        {
            if (!_values.Remove(key, out var previous)) return;
            try { Save(); }
            catch { _values[key] = previous; throw; }
        }
    }

    /// <summary>当前已保存的所有 key，供"插件管理"里给不提供图形配置界面的插件
    /// 生成一份只读的通用 JSON 预览用，插件自己一般用不上该方法。</summary>
    public IReadOnlyDictionary<string, JsonElement> Snapshot()
    {
        if (_remote != null) return _remote.Request<Dictionary<string, JsonElement>>("config.get");
        lock (_gate) return new Dictionary<string, JsonElement>(_values, StringComparer.Ordinal);
    }

    private void Save()
    {
        var local = JsonSerializer.Serialize(_values, SerializeOptions);
        _previousDisk = ConfigMergeStore.Commit(_filePath, local, _previousLocal, _previousDisk, _recoverPrimary,
            publishMirror: text => SettingsFileCopies.WriteCopy(_mirrorPath, text, IsValid),
            onMirrorError: ex => ErrorPresenter.LogFallback($"更新插件设置副本失败：{_mirrorPath}", ex),
            validate: text => Parse(text), isValidBackup: IsValid);
        _previousLocal = local;
        _recoverPrimary = false;
    }
}
