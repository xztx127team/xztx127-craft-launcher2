namespace XCL2.App.Models;

/// <summary>
/// 一个 .minecraft 根目录（类似 PCL 的"文件夹列表"）。
/// 每个 GameFolder 下可以有多个版本(Version)。
/// </summary>
public class GameFolder
{
    public string Name { get; set; } = "当前文件夹";
    public string Path { get; set; } = "";
    public bool IsDefault { get; set; }

    public override string ToString() => Name;
}

/// <summary>
/// .minecraft/versions/<VersionId> 下的一个可运行版本。
/// </summary>
public class GameVersion : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    internal void NotifyPresentationChanged() =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));

    public string Id { get; set; } = "";
    public string McVersion { get; set; } = "";
    public string? ModLoader { get; set; } // Fabric / Forge / NeoForge / Quilt / null
    public string? ModLoaderVersion { get; set; }
    public string FolderPath { get; set; } = "";
    public bool IsInstalled { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string HealthIssue { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public bool HealthUnknown { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string HealthSummary => IsInstalled ? "" : HealthUnknown
        ? "⚠ 状态待检查：" + HealthIssue
        : "⚠ 此实例已损坏或安装未完成：" + HealthIssue + "；请补全文件或重新安装。";

    // 仅实例页的个人显示状态；扫描其它页面时保持默认，不影响启动逻辑。
    [System.Text.Json.Serialization.JsonIgnore] public bool IsFavorite { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? CustomIconPath { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool HasCustomIcon => !string.IsNullOrEmpty(CustomIconPath);
    [System.Text.Json.Serialization.JsonIgnore] public string MetadataSummary { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public string PersonalNotes { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public bool SharesGameDirectory { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string DisplayTitle => (IsFavorite ? "★ " : "") + Id;
    [System.Text.Json.Serialization.JsonIgnore] public string Details => ModLoader is null ? McVersion : $"{McVersion} · {ModLoader} {ModLoaderVersion}";
    [System.Text.Json.Serialization.JsonIgnore] public string FullDisplayToolTip => string.Join("\n", new[] { Id, Details, HealthSummary, MetadataSummary, PersonalNotes.Length > 500 ? PersonalNotes[..500] + "…" : PersonalNotes }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string SubTitle => ModLoader is null
        ? $"{Id}（{McVersion}）"
        : $"{Id}（{McVersion} {ModLoader} {ModLoaderVersion}）";
}
