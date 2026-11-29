using System.IO;
using System.Security.Cryptography;

namespace XCL2.App.Services;

/// <summary>A private, per-architecture Mesa WGL runtime. No files are installed in Java or Windows.</summary>
internal sealed record SoftwareOpenGlRuntime(string Library, string Bootstrap)
{
    // This publisher statically links the llvmpipe WGL implementation into opengl32.dll.
    private const string Release = "26.2.6";
    private const string Publisher = "mmozeiko/build-mesa";
    private const string Resource = "XCL2.App.SoftwareRendering.MesaBootstrap.jar";

    internal static async Task<SoftwareOpenGlRuntime> PrepareAsync(string javaPath, CancellationToken ct)
    {
        var machine = JavaExecutableArchitecture.TryReadArchitecture(javaPath);
        if (machine is not ("x86" or "amd64" or "aarch64"))
            throw new InvalidOperationException(Loc.T("Str_GlRetry_Architecture", "所选 Java 必须为 x86、x64 或 ARM64。"));
        var arch = OpenGlPackagePolicy.NormalizeArchitecture(machine);
        var (archiveHash, dllHash, archiveSize) = arch switch
        {
            "x86" => ("a8959e9032ccbfa118daf371b6a49c8a613409f7208550a4d62747014bdf4933",
                "98f8bcf328140681b3d2fbbe502f7acb847e9ea6faaa4c9911550ff89019ee25", 13136164L),
            "x64" => ("1910245962e3d854589ed11a9a488e84841a01559142fba8b81395271981700b",
                "e833d30337077e5890bf6a7147b7f2d27526b6f4647b32d8c8151fc57860c7f2", 16278300L),
            _ => ("f238bfb90e2dfc5102cd4ff007ef00d9e8a8bb9dbc3e67556dce1291e752124e",
                "ba0a178e850a9e18ad29f0e857f5cbf0d4038ef3b5447905ba64adcd282bd18e", 12919235L)
        };
        var root = Path.Combine(OpenGlDllDownloadService.DefaultFolder, "software", Release, arch);
        ArchiveImportSafety.CheckLinks(root);
        Directory.CreateDirectory(root);
        using var lease = await DownloadTargetLock.AcquireAsync(Path.Combine(root, "prepare"), ct).ConfigureAwait(false);
        var library = Path.Combine(root, "opengl32.dll");
        ArchiveImportSafety.CheckLinks(library);
        if (!File.Exists(library) || JavaExecutableArchitecture.TryReadArchitecture(library) != machine ||
            !string.Equals(await HashFileAsync(library, ct).ConfigureAwait(false), dllHash, StringComparison.OrdinalIgnoreCase))
        {
            using var http = LauncherHttpClientFactory.Create(TimeSpan.FromMinutes(5));
            http.DefaultRequestHeaders.UserAgent.ParseAdd("XCL2");
            var name = $"mesa-llvmpipe-{arch}-{Release}.7z";
            var package = new OpenGlPackage(name, $"https://github.com/{Publisher}/releases/download/{Release}/{name}",
                archiveSize, archiveHash, Publisher);
            var error = Loc.T("Str_GlRetry_Verify", "无法验证 Mesa 软件包。请检查网络后重试。");
            var archive = Path.Combine(root, package.Name);
            if (!await Task.Run(() => OpenGlArchiveInstaller.CanReusePackage(archive, package), ct).ConfigureAwait(false))
                await DownloadEndpoints.DownloadFilesWithFallbackAsync(http, new[] { package.Url }, DownloadEndpoints.PreferMirror,
                    archive, error, ct: ct, expectedSize: package.Size, expectedSha256: package.Sha256,
                    validateFile: OpenGlArchiveInstaller.ValidateArchive).ConfigureAwait(false);
            var staging = Path.Combine(root, ".prepare-" + Guid.NewGuid().ToString("N"));
            try
            {
                var result = await OpenGlArchiveInstaller.InstallAsync(archive, staging, arch, ct).ConfigureAwait(false);
                var checksum = await HashFileAsync(result.LibraryPath, ct).ConfigureAwait(false);
                if (!string.Equals(dllHash, checksum, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(error);
                File.Move(result.LibraryPath, library, true);
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LauncherLogService.AppendLine(ex.Message); }
            }
        }
        var bootstrap = Path.Combine(root, "MesaBootstrap.jar");
        ArchiveImportSafety.CheckLinks(bootstrap);
        using var resource = typeof(SoftwareOpenGlRuntime).Assembly.GetManifestResourceStream(Resource)
            ?? throw new FileNotFoundException(Resource);
        using var memory = new MemoryStream();
        await resource.CopyToAsync(memory, ct).ConfigureAwait(false);
        var bytes = memory.ToArray();
        if (!File.Exists(bootstrap) || await HashFileAsync(bootstrap, ct).ConfigureAwait(false) != Convert.ToHexString(SHA256.HashData(bytes)))
        {
            var temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".jar.tmp");
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
                File.Move(temp, bootstrap, true);
            }
            finally { File.Delete(temp); }
        }
        return new(library, bootstrap);
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false));
    }

    internal void Apply(List<string> arguments)
    {
        var classpath = arguments.IndexOf("-cp");
        if (classpath < 0) throw new InvalidOperationException("Missing JVM class path.");
        // Limit replacements to JVM properties. A game or mod may have a similarly named argument.
        for (var i = classpath - 1; i >= 0; i--)
            if (arguments[i].StartsWith("-Dorg.lwjgl.opengl.libname=", StringComparison.Ordinal) ||
                arguments[i].StartsWith("-Dorg.lwjgl.opengl.Display.allowSoftwareOpenGL=", StringComparison.Ordinal))
                arguments.RemoveAt(i);
        // A supported manifest, a mod or a plugin may supply an explicit backend. Keep
        // the game's existing argument form, and do not invent a flag for older versions.
        var gameStart = arguments.IndexOf("-cp") + 3;
        for (int i = gameStart; i < arguments.Count; i++)
        {
            if (arguments[i].Equals("--graphicsBackend", StringComparison.Ordinal) && i + 1 < arguments.Count &&
                !arguments[i + 1].StartsWith("-", StringComparison.Ordinal))
                arguments[++i] = InstanceConfigService.GraphicsApiOpenGl;
            else if (arguments[i].StartsWith("--graphicsBackend=", StringComparison.Ordinal))
                arguments[i] = "--graphicsBackend=" + InstanceConfigService.GraphicsApiOpenGl;
        }
        arguments.InsertRange(0, new[] { "-javaagent:" + Bootstrap, "-Dorg.lwjgl.opengl.libname=" + Library,
            "-Dorg.lwjgl.opengl.Display.allowSoftwareOpenGL=true" });
    }
}
