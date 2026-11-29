namespace XCL2.App.Services;

/// <summary>Only prepares a request for the author. It cannot issue or approve a permanent key.</summary>
public static class ExperimentalKeyRequestPolicy
{
    public const string AuthorEmail = "xztx127@gmail.com";
    public const string ReviewNotice = "永久密钥需要联系作者申请。作者审核通过后，会由作者发送密钥；提交申请不代表已获批准。";

    public static string BuildTemplate(string deviceId, string featureId, string? purpose = null)
    {
        if (!Guid.TryParseExact(deviceId, "N", out _)) throw new ArgumentException("设备申请编号无效。", nameof(deviceId));
        var feature = ExperimentalFeatureCatalog.All.FirstOrDefault(f => f.Id == featureId);
        if (feature == null && featureId != "*") throw new ArgumentException("申请的功能不存在。", nameof(featureId));
        var description = string.IsNullOrWhiteSpace(purpose) ? "（请填写实际使用目的）" : purpose.Trim();
        if (description.Length > 1500) throw new ArgumentException("使用目的请控制在 1500 字以内。", nameof(purpose));
        return $"作者你好，我想申请 XCL2 实验功能永久密钥，请你审核。\n\n" +
            $"申请功能：{feature?.Title ?? "全部实验功能"}\n功能 ID：{featureId}\n设备申请编号：{deviceId}\n" +
            $"使用目的：{description}\n\n" +
            "我理解这些功能仍在实验阶段，会自行备份重要数据。\n" +
            "我理解永久密钥不会自动生成或发放，需要经过作者审核；如审核通过，请作者将密钥发给我。\n谢谢！";
    }

    public static string BuildMailto(string deviceId, string featureId, string? purpose = null)
        => "mailto:" + AuthorEmail + "?subject=" + Uri.EscapeDataString("XCL2 实验功能永久密钥申请（请作者审核）")
            + "&body=" + Uri.EscapeDataString(BuildTemplate(deviceId, featureId, purpose));
}
