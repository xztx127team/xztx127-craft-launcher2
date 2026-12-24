using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Documents;
using XCL2.App.Services;

namespace XCL2.App.Views;

public partial class MainWindow
{
    // Only the startup sequence calls this. Changing the holiday preview or the calendar never triggers it.
    private readonly DateTime _startupDate = DateTime.Today;

    private async Task ShowChangjinNoticeAsync()
    {
        bool Eligible() => !_isWindowClosed && !_windowCloseCommitted && _startupDate is { Month: 12, Day: 24, Year: > 1950 }
            && DateTime.Today == _startupDate && ConfigService.Config.LastChangjinNoticeYear != _startupDate.Year
            && LocalizationService.CurrentLanguageCode == "zh-Hans";
        if (!Eligible()) return;

        try
        {
            // Only request the country of the current connection. No account, device or IP is added to the URL.
            using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 4096
            };
            using var response = JsonDocument.Parse(await client.GetStringAsync("https://api.country.is/"));
            if (response.RootElement.ValueKind != JsonValueKind.Object ||
                !response.RootElement.TryGetProperty("country", out var country) ||
                country.ValueKind != JsonValueKind.String || country.GetString() != "CN") return;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return; // Unknown region. Never infer it from language, timezone or system locale.
        }

        if (!Eligible()) return;
        int anniversary = _startupDate.Year - 1950;
        var dialog = MessageBoxDialog.CreateChangjinNotice(anniversary);
        void OnShown(object sender, RoutedEventArgs e)
        {
            dialog.Loaded -= OnShown;
            ConfigService.Config.LastChangjinNoticeYear = _startupDate.Year;
            try { ConfigService.Save(); }
            catch (Exception ex) { ErrorPresenter.LogFallback("保存纪念日提示年份失败",ex); }
        }
        dialog.Loaded += OnShown;
        await OverlayDialogService.ShowModalAsync(dialog);
    }
}

public partial class MessageBoxDialog
{
    internal bool IsStartupNotice { get; private init; }

    internal static MessageBoxDialog CreateChangjinNotice(int anniversary)
    {
        var dialog = new MessageBoxDialog("", "铭记长津湖战役", XclMessageKind.Info, XclMessageButtons.OK)
        {
            IsStartupNotice = true
        };
        var lines = dialog.MessageText.Inlines;
        lines.Add(new Run("这不但是平安夜，也是不平安的长津湖纪念日。1950年11月，抗美援朝战争中，以美国为首的“联合国军”进犯朝鲜长津湖地区。中国人民志愿军第9兵团紧急赶赴。彼时，朝鲜遭遇数十年不遇的极寒，气温低至零下40℃。\n\n"));
        lines.Add(new Run("同年11月27日，长津湖战役打响。中国人民志愿军在冻饿交加、装备悬殊的极端条件下，与武装到牙齿的美军殊死搏斗，"));
        lines.Add(new Bold(new Run("1950年12月24日")));
        lines.Add(new Run("  人民志愿军拼来了这场胜利。\n\n今天，铭记长津湖战役，致敬最可爱的人！\n"));
        lines.Add(new Run($"今天是第{anniversary}个长津湖纪念日，铭记历史！"));
        return dialog;
    }
}
