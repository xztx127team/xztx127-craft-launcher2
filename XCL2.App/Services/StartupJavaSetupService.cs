using System.IO;
using System.Windows;
using XCL2.App.Views;

namespace XCL2.App.Services;

public static class StartupJavaSetupService
{
    private static bool _checked;
    private static int _checking;
    private static int _visibilityRetries;
    internal static async Task CheckAsync(ConfigService config, Func<Task<List<JavaCandidate>>> startupScan)
    {
        if (_checked || Interlocked.Exchange(ref _checking, 1) != 0) return;
        try
        {
            if (config.Config.SuppressMissingJavaPrompt) { _checked = true; return; }
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var candidates = await startupScan().WaitAsync(stop.Token);
            var seen = candidates.Select(candidate => JavaEnvironmentPaths.RuntimeKey(candidate.JavawPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var verified = candidates.Any(c => JavaVersionOutputPolicy.ParseMajorValue(c.Version) is > 0
                && JavaEnvironmentPaths.ResolveExecutable(c.JavawPath) != null);
            // The first-run wizard can install/register Java after the startup scan began.
            if (!verified)
            {
                var added = config.Config.InstalledJavas.Select(entry => entry.JavawPath).Append(config.Config.JavaPath ?? "")
                    .Select(path => JavaEnvironmentPaths.ResolveExecutable(path)).OfType<string>()
                    .Where(path => seen.Add(JavaEnvironmentPaths.RuntimeKey(path))).ToArray();
                foreach (var executable in added)
                {
                    var version = await Task.Run(() => JavaProcessProbe.ReadVersionAsync(executable, stop.Token), stop.Token);
                    if (version != null) { verified = true; break; }
                }
            }
            if (!JavaPackagePolicy.ShouldPrompt(config.Config.SuppressMissingJavaPrompt, verified)) { _checked = true; return; }
            // ContentRendered can race with the first navigation/update overlay. Leave the
            // check retryable until the main window is actually visible instead of consuming
            // the one-shot flag and losing the prompt for the whole process.
            if (Application.Current?.MainWindow?.IsVisible != true)
            {
                // A first ContentRendered callback can arrive while the host is still
                // being activated. Requeue once on the UI dispatcher so the prompt is
                // not lost just because the window was momentarily hidden.
                if (Interlocked.Increment(ref _visibilityRetries) <= 3)
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => _ = CheckAsync(config, startupScan)));
                else
                    Volatile.Write(ref _visibilityRetries, 0);
                return;
            }
            Volatile.Write(ref _visibilityRetries, 0);
            var dialog = new MissingJavaDialog(seen.Count > 0);
            var download = await OverlayDialogService.ShowModalAsync(dialog) == true;
            config.Config.SuppressMissingJavaPrompt = dialog.SuppressFuturePrompts;
            config.Save();
            // The user has made the decision for this startup. Do not reopen the same
            // prompt from a second ContentRendered/navigation callback; a failed download
            // is the only case that remains retryable.
            if (!download) { _checked = true; return; }
            var request = new JavaDownloadRequest(dialog.MajorVersion, Environment.Is64BitOperatingSystem ? "x64" : "x86", JavaInstallMode.Portable, dialog.PackageKind);
            var path = await JavaDownloadQueueService.DownloadAsync(new JavaService(), request);
            config.RegisterJava(path, dialog.MajorVersion, "Downloaded");
            config.Config.PreferredJavaPackageKind = dialog.PackageKind.ToString();
            config.Save();
            ToastService.ShowSuccess("Java 已下载并加入 Java 列表，各游戏将在启动时匹配版本。");
            _checked = true;
        }
        catch (OperationCanceledException) { LauncherLogService.AppendLine("[Java 检测] 检测超时或下载已取消，将在下次启动重新检测。"); }
        catch (Exception ex) { ErrorPresenter.ShowDownloadFailure("Java 检测或下载未完成，可在设置中重试。", ex.ToString(), "Java 设置"); }
        finally { Volatile.Write(ref _checking, 0); }
    }
}
