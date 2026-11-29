namespace XCL2.App.Services;

internal static class WebDownloadIntegrity
{
    // WebView2 may complete a response with a content-length mismatch when the
    // server provides no strong validators. Do not publish that partial file.
    internal static bool IsComplete(long fileLength, long bytesReceived, ulong? expectedBytes) =>
        fileLength >= 0 && bytesReceived == fileLength &&
        (!expectedBytes.HasValue || (ulong)fileLength == expectedBytes.Value);
}
