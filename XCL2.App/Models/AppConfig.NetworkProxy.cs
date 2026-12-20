namespace XCL2.App.Models;

public enum DownloadProxyMode
{
    System,
    Direct,
    Custom
}

public partial class AppConfig
{
    public DownloadProxyMode DownloadProxyMode { get; set; } = DownloadProxyMode.System;
    public string DownloadProxyHost { get; set; } = "127.0.0.1";
    public int DownloadProxyPort { get; set; } = 7890;
    public string DownloadProxyScheme { get; set; } = "http";
}
