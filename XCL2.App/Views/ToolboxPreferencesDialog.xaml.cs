using System.Windows;
using System.Windows.Controls;
using XCL2.App.Models;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class ToolboxPreferencesDialog : OverlayDialogControl
{
    private readonly AppConfig _cfg;
    private readonly List<(int Id, string Name)> _ordered;
    public ToolboxPreferencesDialog(AppConfig cfg)
    {
        _cfg = cfg;
        InitializeComponent();
        // 同工具箱 TabItem 顺序；只存 ID，不存翻译后的标题。
        string[] names = { XCL2.App.Services.Loc.T("Str_Legacy_59113a859778b80a", "成就图片"), XCL2.App.Services.Loc.T("Str_Legacy_e70dbb240d52c623", "皮肤头像"), XCL2.App.Services.Loc.T("Str_Legacy_b0c9a95932e79aff", "文件下载"), XCL2.App.Services.Loc.T("Str_Legacy_0b355452f9d32d73", "加载器下载"), XCL2.App.Services.Loc.T("Str_Legacy_1f017ba3f3b8c241", "系统工具"), XCL2.App.Services.Loc.T("Str_Legacy_99cb6cfaa37b877d", "计算器"), XCL2.App.Services.Loc.T("Str_Legacy_daf012c2cbbdf2d0", "桌面便签"), XCL2.App.Services.Loc.T("Str_Legacy_378e05c54e92d725", "电脑清理"), XCL2.App.Services.Loc.T("Str_Legacy_a870ec34a518d470", "服务器测速"), XCL2.App.Services.Loc.T("Str_Legacy_f42459c35e7f5e0a", "坐标换算"), XCL2.App.Services.Loc.T("Str_Legacy_87b35eb866980f0b", "颜色代码编辑器"), XCL2.App.Services.Loc.T("Str_Legacy_6552115e4b567e60", "系统内存监视"), XCL2.App.Services.Loc.T("Str_Legacy_f71dc9b27594e794", "离线UUID生成器"), XCL2.App.Services.Loc.T("Str_Legacy_b9bcbf5ba377432b", "JVM参数生成器"), XCL2.App.Services.Loc.T("Str_Legacy_21c05e6d0268623a", "资源包校验"), XCL2.App.Services.Loc.T("Str_Legacy_50dfa8d4d693a316", "快捷键速查"), XCL2.App.Services.Loc.T("Str_Legacy_10f39f5d07730fae", "随机种子"), XCL2.App.Services.Loc.T("Str_Legacy_2aaa493c20d91e9a", "种子结构查询"), XCL2.App.Services.Loc.T("Str_Legacy_7a11407f977888d7", "经验等级计算"), XCL2.App.Services.Loc.T("Str_Legacy_1bbcc1be0fca69fc", "坐标距离"), XCL2.App.Services.Loc.T("Str_Legacy_d9ea4e8fd98d86c7", "指令生成器"), XCL2.App.Services.Loc.T("Str_Legacy_aec11ec9ba741adb", "Base64编解码"), XCL2.App.Services.Loc.T("Str_Legacy_78d95b1363ec9d57", "游戏时间换算"), XCL2.App.Services.Loc.T("Str_Legacy_3d180cf64e4c8ea0", "堆叠格子"), XCL2.App.Services.Loc.T("Str_Legacy_103110c399675ddd", "RGB颜色转换"), XCL2.App.Services.Loc.T("Str_Legacy_cc792c25a9160308", "红石延时"), XCL2.App.Services.Loc.T("Str_Legacy_1e83eed671dc35ad", "随机玩家名"), XCL2.App.Services.Loc.T("Str_Legacy_3518fa2949dd6ddf", "MOTD长度检查"), XCL2.App.Services.Loc.T("Str_Legacy_fd8d933e73228893", "时间戳"), XCL2.App.Services.Loc.T("Str_Legacy_86d2ca5ed0e4c8de", "服务器地址解析"), XCL2.App.Services.Loc.T("Str_Legacy_32720e82b3c3dcdf", "药水时长"), XCL2.App.Services.Loc.T("Str_Legacy_67daca1f041d6b69", "颜色代码速查"), XCL2.App.Services.Loc.T("Str_Legacy_73765a1fdd24d9e6", "附魔书架计算"), XCL2.App.Services.Loc.T("Str_Legacy_93fc42c6da2c5435", "数据包互转"), "Web2", XCL2.App.Services.Loc.T("Str_Legacy_1e5bf8afd00c5c93", "下载正版账户皮肤"), XCL2.App.Services.Loc.T("Str_Legacy_6dd0adcf54383e3f", "服务器探测") };
        names = names.Concat(UtilityToolCatalog.All.Select(tool => tool.Title)).Concat(new[] { Loc.T("Str_Legacy_e52ee30cb5df53d5", "游戏图标与原版物品下载"),
            Loc.T("Str_Legacy_a1682ca8462e0e20", "动画、粒子与绿幕视频素材"),
            Loc.T("Str_Legacy_134d88fd296c7eca", "MC 主题 3D 文字下载"),
            Loc.T("Str_Legacy_48f9487728d3bfed", "截屏录屏"),
            Loc.T("Str_WindowPin_Title", "窗口置顶"), Loc.T("Str_Nbt_Title", "NBT 文件编辑器") }).ToArray();
        var indices = (cfg.ToolboxPinnedTabOrder ?? new List<int>()).Where(i => i >= 0 && i < names.Length).Distinct().ToList();
        indices.AddRange(Enumerable.Range(0, names.Length).Except(indices));
        _ordered = indices.Select(i => (i, names[i])).ToList();
        VisibleCountCombo.SelectedIndex = Math.Clamp(cfg.ToolboxVisibleCount, 1, 8) - 1;
        Refresh();
    }
    private void Refresh(int index = 0)
    {
        ToolOrderList.Items.Clear();
        foreach (var tool in _ordered) ToolOrderList.Items.Add($"{ToolboxPage.ToolboxIcon(tool.Id)} {tool.Name}");
        ToolOrderList.SelectedIndex = Math.Clamp(index, 0, _ordered.Count - 1);
    }
    private void MoveUp_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => Move(1);
    private void Move(int delta)
    {
        var i = ToolOrderList.SelectedIndex;
        if (i < 0 || i + delta < 0 || i + delta >= _ordered.Count) return;
        (_ordered[i], _ordered[i + delta]) = (_ordered[i + delta], _ordered[i]);
        Refresh(i + delta);
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWith(false);
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _cfg.ToolboxPreferencesCustomized = true;
        _cfg.ToolboxVisibleCount = VisibleCountCombo.SelectedIndex + 1;
        _cfg.ToolboxPinnedTabOrder = _ordered.Select(x => x.Id).ToList();
        CloseWith(true);
    }
}
