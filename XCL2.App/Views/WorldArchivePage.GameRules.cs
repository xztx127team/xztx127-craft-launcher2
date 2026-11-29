using System.Windows;
using System.Windows.Controls;
using XCL2.App.Services.Worlds;

namespace XCL2.App.Views;

public sealed partial class WorldArchivePage
{
    private readonly StackPanel _ruleSwitches = new();
    private readonly Dictionary<string, ComboBox> _ruleControls = new(StringComparer.Ordinal);
    private bool _syncingRules;
    private static readonly IReadOnlyDictionary<string, string> RuleLabels = new Dictionary<string, string>
    {
        ["keepInventory"] = "死亡不掉落", ["doMobSpawning"] = "生成生物", ["mobGriefing"] = "生物破坏地形",
        ["doDaylightCycle"] = "昼夜交替", ["doWeatherCycle"] = "天气变化", ["doFireTick"] = "火焰蔓延",
        ["naturalRegeneration"] = "自然恢复生命", ["doImmediateRespawn"] = "立即重生", ["doInsomnia"] = "生成幻翼",
        ["doPatrolSpawning"] = "生成灾厄巡逻队", ["doTraderSpawning"] = "生成流浪商人", ["doWardenSpawning"] = "生成监守者",
        ["doEntityDrops"] = "实体掉落物品", ["doMobLoot"] = "生物掉落战利品", ["doTileDrops"] = "方块掉落物品",
        ["fallDamage"] = "摔落伤害", ["fireDamage"] = "火焰伤害", ["drowningDamage"] = "溺水伤害",
        ["freezeDamage"] = "冰冻伤害", ["showDeathMessages"] = "死亡消息", ["announceAdvancements"] = "进度公告",
        ["sendCommandFeedback"] = "指令反馈", ["commandBlockOutput"] = "命令方块输出",
        ["disableRaids"] = "禁用袭击", ["doLimitedCrafting"] = "限制合成", ["spectatorsGenerateChunks"] = "旁观者生成区块",
        ["globalSoundEvents"] = "全局声音事件", ["blockExplosionDropDecay"] = "方块爆炸损失掉落",
        ["tntExplosionDropDecay"] = "TNT 爆炸损失掉落", ["mobExplosionDropDecay"] = "生物爆炸损失掉落"
    };
    private void LoadRuleControls(WorldSettings settings)
    {
        _syncingRules = true;
        try
        {
            _ruleSwitches.Children.Clear(); _ruleControls.Clear();
            // Only expose rules stored by this game's version; keepInventory is also offered for older
            // worlds that omit default-valued rules. Unknown/mod rules remain editable and preserved.
            var keys = settings.GameRules.Where(p => p.Value is "true" or "false").Select(p => p.Key).ToList();
            if (!keys.Any(k => k.Contains(':'))) keys.Add("keepInventory");
            foreach (var key in keys.Distinct(StringComparer.Ordinal).OrderBy(k => k == "keepInventory" ? "" : k))
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var combo = new ComboBox { Width = 125, ItemsSource = new[] { XCL2.App.Services.Loc.T("Str_Legacy_b60c695b3120bdab", "保留原值"), XCL2.App.Services.Loc.T("Str_Legacy_7f98e57e87d3a545", "开启"), XCL2.App.Services.Loc.T("Str_Common_Close", "关闭") },
                    SelectedIndex = settings.GameRules.GetValueOrDefault(key) switch { "true" => 1, "false" => 2, _ => 0 }, Tag = key };
                DockPanel.SetDock(combo, Dock.Right); row.Children.Add(combo);
                row.Children.Add(new TextBlock { Text = (RuleLabels.GetValueOrDefault(key) ?? key) + "  ·  " + key,
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                _ruleControls[key] = combo; _ruleSwitches.Children.Add(row);
                combo.SelectionChanged += (_, _) =>
                {
                    if (_syncingRules) return;
                    var lines = _rules.Text.Split('\n').Where(line => line.Split('=')[0].Trim() != key).ToList();
                    var value = combo.SelectedIndex switch { 1 => "true", 2 => "false", _ => settings.GameRules.GetValueOrDefault(key) };
                    if (value != null) lines.Add(key + "=" + value);
                    _rules.Text = string.Join("\n", lines.Where(line => !string.IsNullOrWhiteSpace(line)));
                };
            }
        }
        finally { _syncingRules = false; }
    }
    private void SyncRuleControls()
    {
        if (_syncingRules) return;
        _syncingRules = true;
        try
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in _rules.Text.Split('\n'))
            { var i = line.IndexOf('='); if (i > 0) values[line[..i].Trim()] = line[(i + 1)..].Trim(); }
            foreach (var pair in _ruleControls)
                pair.Value.SelectedIndex = values.GetValueOrDefault(pair.Key) switch { "true" => 1, "false" => 2, _ => 0 };
        }
        finally { _syncingRules = false; }
    }
}
