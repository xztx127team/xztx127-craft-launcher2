using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace XCL2.App.Services;

/// <summary>
/// Native WebView2 is an HwndHost, which cannot blend into an AllowsTransparency
/// window. Choose the WPF composition control for that host; ordinary windows keep
/// the native renderer (including its protected-video and performance advantages).
/// Both renderers expose the same CoreWebView2 navigation and download events.
/// </summary>
public sealed class CompatibleWebView : ContentControl, IDisposable
{
    private IWebView2? _browser;
    private Task? _initialization;
    private bool _disposed;

    public CompatibleWebView()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    // Match WebView2's null-before-initialization behavior for existing disposal checks.
    public CoreWebView2 CoreWebView2 => _browser?.CoreWebView2!;

    public Task EnsureCoreWebView2Async()
    {
        Dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialization is null || _initialization.IsFaulted || _initialization.IsCanceled)
            _initialization = InitializeAsync();
        return _initialization;
    }

    private async Task InitializeAsync()
    {
        var owner = Window.GetWindow(this)
            ?? throw new InvalidOperationException("Attach the web view to its window before initialization.");
        // Do not fall back to an HWND child inside a layered window: that can silently
        // display a blank page. Callers already offer the external browser on failure.
        IWebView2 browser = owner.AllowsTransparency ? CreateCompositionBrowser() : new WebView2();
        _browser = browser;
        var element = (FrameworkElement)browser;
        element.HorizontalAlignment = HorizontalAlignment.Stretch;
        element.VerticalAlignment = VerticalAlignment.Stretch;
        Content = element;
        try
        {
            // Keep existing profiles (and browser sign-in) when upgrading a portable install.
            // New installs can live under Program Files without asking Edge to write beside the EXE.
            var executable = Environment.ProcessPath;
            var legacyProfile = executable + ".WebView2";
            if (string.IsNullOrEmpty(executable) || !Directory.Exists(legacyProfile))
            {
                browser.CreationProperties = new CoreWebView2CreationProperties
                {
                    UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "XCL2", "WebView2")
                };
            }
            await browser.EnsureCoreWebView2Async();
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
        catch
        {
            if (ReferenceEquals(_browser, browser))
            {
                _browser = null;
                Content = null;
                try { (browser as IDisposable)?.Dispose(); }
                catch (Exception ex) { ErrorPresenter.LogFallback("Dispose failed web view initialization", ex); }
            }
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IWebView2 CreateCompositionBrowser()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
            || !Windows.Graphics.Capture.GraphicsCaptureSession.IsSupported())
            throw new PlatformNotSupportedException("WebView2 composition is unavailable on this Windows system.");
        return new WebView2CompositionControl();
    }

    public void Dispose()
    {
        Dispatcher.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        var browser = _browser;
        _browser = null;
        Content = null;
        (browser as IDisposable)?.Dispose();
    }
}
