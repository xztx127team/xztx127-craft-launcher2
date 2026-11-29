using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace XCL2.App.Services;

/// <summary>JNI ABI adapter. Every JNIEnv call stays on the dedicated JVM thread; no managed thread borrows it.
/// Table indices/structs: Oracle JNI 24 functions.html, types.html and invocation.html.</summary>
internal sealed class InProcessJvmNative
{
    private const int JniVersion18 = 0x00010008;
    [StructLayout(LayoutKind.Sequential)] private struct VmOption { public IntPtr Text, Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct VmArguments { public int Version, Count; public IntPtr Options; public byte IgnoreUnknown; }
    [StructLayout(LayoutKind.Explicit, Size = 8)] private struct Value
    { [FieldOffset(0)] public IntPtr Object; [FieldOffset(0)] public byte Boolean; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int CreateVm(out IntPtr vm, out IntPtr env, ref VmArguments args);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int CreatedVms(IntPtr buffer, int length, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int DestroyVm(IntPtr vm);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate IntPtr FindClassFn(IntPtr env, IntPtr name);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate IntPtr MethodFn(IntPtr env, IntPtr type, IntPtr name, IntPtr signature);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate IntPtr NewObjectFn(IntPtr env, IntPtr type, IntPtr method, IntPtr values);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void StaticVoidFn(IntPtr env, IntPtr type, IntPtr method, IntPtr values);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate IntPtr NewStringFn(IntPtr env, IntPtr chars, int length);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate IntPtr NewArrayFn(IntPtr env, int count, IntPtr type, IntPtr initial);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void SetArrayFn(IntPtr env, IntPtr array, int index, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate IntPtr ReferenceFn(IntPtr env, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void DeleteReferenceFn(IntPtr env, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate byte ExceptionCheckFn(IntPtr env);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void ExceptionDescribeFn(IntPtr env);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int VfprintfHook(IntPtr stream, IntPtr format, IntPtr arguments);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr AddDllDirectory(string path);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveDllDirectory(IntPtr cookie);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string module);
    [DllImport("kernel32.dll")] private static extern uint GetACP();
    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int _vsnprintf(IntPtr buffer, UIntPtr count, IntPtr format, IntPtr arguments);

    // JVM modules/hooks remain rooted until host exit. Unloading HotSpot after DestroyJavaVM is unsupported.
    private static readonly List<object> LifetimeRoots = new();
    private readonly List<IntPtr> _globals = new();
    private readonly Action<string> _log;
    private readonly Encoding _platformEncoding;
    private IntPtr _vm, _env;
    internal bool HasVm => _vm != IntPtr.Zero;

    internal InProcessJvmNative(Action<string> log)
    {
        _log = log;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _platformEncoding = Encoding.GetEncoding((int)GetACP(), EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
    }

    internal void Create(string library, IReadOnlyList<string> options)
    {
        if (GetModuleHandleW("jvm.dll") != IntPtr.Zero)
            throw new InvalidOperationException("宿主已经加载过 JVM。为避免多个 VM 或不同 Java 运行时冲突，请重启启动器后再试。");
        // The parent bin contains the runtime's CRT/Java DLLs; do not alter PATH, CWD or global standard handles.
        var runtimeBin = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(library)!)!;
        var directoryCookie = AddDllDirectory(runtimeBin);
        if (directoryCookie == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法添加所选 JVM 的 DLL 搜索目录。");
        var module = LoadLibraryExW(library, IntPtr.Zero, 0x00000100 | 0x00001000);
        if (module == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            RemoveDllDirectory(directoryCookie);
            throw new Win32Exception(error, "jvm.dll 或其依赖无法加载；未切换为外部 Java。");
        }
        lock (LifetimeRoots) { LifetimeRoots.Add(module); LifetimeRoots.Add(directoryCookie); }
        var create = Marshal.GetDelegateForFunctionPointer<CreateVm>(NativeLibrary.GetExport(module, "JNI_CreateJavaVM"));
        var existing = Marshal.GetDelegateForFunctionPointer<CreatedVms>(NativeLibrary.GetExport(module, "JNI_GetCreatedJavaVMs"));
        var existingBuffer = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteIntPtr(existingBuffer, IntPtr.Zero);
            if (existing(existingBuffer, 1, out var count) != 0 || count != 0)
                throw new InvalidOperationException("检测到已有 JVM，禁止在同一进程再次创建。");
        }
        finally { Marshal.FreeHGlobal(existingBuffer); }
        var hook = new VfprintfHook(WriteVmDiagnostic);
        lock (LifetimeRoots) LifetimeRoots.Add(hook);
        var allocated = new List<IntPtr>();
        var block = Marshal.AllocHGlobal((options.Count + 1) * Marshal.SizeOf<VmOption>());
        try
        {
            for (var i = 0; i <= options.Count; i++)
            {
                // JNI VM optionString uses the platform encoding, not modified UTF-8. Reject lossy conversion.
                var text = i == options.Count ? "vfprintf" : options[i];
                byte[] bytes;
                try { bytes = _platformEncoding.GetBytes(text); }
                catch (EncoderFallbackException) { throw new InvalidOperationException("所选 JVM 的启动参数包含当前系统代码页不能表示的字符，请改用独立进程模式或移动 Java/游戏路径。"); }
                var pointer = Marshal.AllocHGlobal(bytes.Length + 1); allocated.Add(pointer);
                Marshal.Copy(bytes, 0, pointer, bytes.Length); Marshal.WriteByte(pointer, bytes.Length, 0);
                Marshal.StructureToPtr(new VmOption { Text = pointer, Extra = i == options.Count ? Marshal.GetFunctionPointerForDelegate(hook) : IntPtr.Zero },
                    IntPtr.Add(block, i * Marshal.SizeOf<VmOption>()), false);
            }
            var args = new VmArguments { Version = JniVersion18, Count = options.Count + 1, Options = block, IgnoreUnknown = 0 };
            var result = create(out var vm, out var env, ref args);
            if (result != 0 || vm == IntPtr.Zero || env == IntPtr.Zero)
                throw new InvalidOperationException("JNI_CreateJavaVM 失败，返回码 " + result + "。当前启动器会话不会再次创建 JVM，请重启后调整配置。");
            _vm = vm; _env = env; // Error returns do not promise usable output pointers; never call Destroy through them.
        }
        finally { foreach (var pointer in allocated) Marshal.FreeHGlobal(pointer); Marshal.FreeHGlobal(block); }
    }

    internal void RedirectJavaOutput(string path)
    {
        var outputClass = Class("java/io/FileOutputStream");
        var streamClass = Class("java/io/PrintStream");
        var systemClass = Class("java/lang/System");
        var fileName = JavaString(path); var charset = JavaString("UTF-8");
        var output = Construct(outputClass, "(Ljava/lang/String;Z)V", new Value { Object = fileName }, new Value { Boolean = 1 });
        var stream = Construct(streamClass, "(Ljava/io/OutputStream;ZLjava/lang/String;)V", new Value { Object = output }, new Value { Boolean = 1 }, new Value { Object = charset });
        CallStatic(systemClass, "setOut", "(Ljava/io/PrintStream;)V", new Value { Object = stream });
        CallStatic(systemClass, "setErr", "(Ljava/io/PrintStream;)V", new Value { Object = stream });
        DeleteLocal(outputClass); DeleteLocal(streamClass); DeleteLocal(systemClass);
        DeleteLocal(fileName); DeleteLocal(charset); DeleteLocal(output); DeleteLocal(stream);
    }

    internal void InvokeMain(string mainClass, IReadOnlyList<string> arguments)
    {
        var localClass = Class(mainClass.Replace('.', '/'));
        var type = Global(localClass); DeleteLocal(localClass);
        var stringClass = Class("java/lang/String");
        var array = Function<NewArrayFn>(172)(_env, arguments.Count, stringClass, IntPtr.Zero);
        Check("创建游戏参数数组"); Require(array, "游戏参数数组");
        var rootedArray = Global(array); DeleteLocal(array);
        for (var i = 0; i < arguments.Count; i++)
        {
            var value = JavaString(arguments[i]);
            Function<SetArrayFn>(174)(_env, rootedArray, i, value);
            DeleteLocal(value); Check("设置游戏参数");
        }
        DeleteLocal(stringClass);
        CallStatic(type, "main", "([Ljava/lang/String;)V", new Value { Object = rootedArray });
    }

    internal int Destroy()
    {
        if (_vm == IntPtr.Zero) return 0;
        if (_env != IntPtr.Zero)
        {
            foreach (var reference in _globals) Function<DeleteReferenceFn>(22)(_env, reference);
            _globals.Clear();
        }
        // This waits for Java's non-daemon threads. A returned main() alone is not a completed game session.
        var destroy = Marshal.GetDelegateForFunctionPointer<DestroyVm>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(_vm), 3 * IntPtr.Size));
        var result = destroy(_vm);
        if (result == 0) { _vm = IntPtr.Zero; _env = IntPtr.Zero; }
        else
        {
            // No Java frames remain on this caller. A failed destruction must not leave a managed
            // background thread attached as a non-daemon native thread when that thread returns.
            var detach = Marshal.GetDelegateForFunctionPointer<DestroyVm>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(_vm), 5 * IntPtr.Size));
            var detached = detach(_vm);
            if (detached == 0) _env = IntPtr.Zero;
            _log("[内嵌 JVM] DestroyJavaVM 未成功；专用调用线程解除附加的返回码：" + detached);
        }
        return result;
    }

    private T Function<T>(int index) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(_env), index * IntPtr.Size));
    private IntPtr Class(string name)
    {
        using var text = ModifiedUtf8(name);
        var result = Function<FindClassFn>(6)(_env, text.Pointer); Check("加载主类/Java 类"); return Require(result, "Java 类 " + name);
    }
    private IntPtr Method(IntPtr type, string name, string signature, bool isStatic)
    {
        using var method = ModifiedUtf8(name); using var descriptor = ModifiedUtf8(signature);
        var result = Function<MethodFn>(isStatic ? 113 : 33)(_env, type, method.Pointer, descriptor.Pointer);
        Check("解析 Java 方法 " + name); return Require(result, "Java 方法 " + name);
    }
    private IntPtr Construct(IntPtr type, string signature, params Value[] values)
    {
        var method = Method(type, "<init>", signature, false);
        using var args = Values(values);
        var result = Function<NewObjectFn>(30)(_env, type, method, args.Pointer); Check("创建 Java 对象"); return Require(result, "Java 对象");
    }
    private void CallStatic(IntPtr type, string name, string signature, params Value[] values)
    {
        var method = Method(type, name, signature, true);
        using var args = Values(values);
        Function<StaticVoidFn>(143)(_env, type, method, args.Pointer); Check("Java " + name + " 方法");
    }
    private IntPtr JavaString(string value)
    {
        var chars = Marshal.StringToHGlobalUni(value);
        try { var result = Function<NewStringFn>(163)(_env, chars, value.Length); Check("创建 Java 字符串"); return Require(result, "Java 字符串"); }
        finally { Marshal.FreeHGlobal(chars); }
    }
    private IntPtr Global(IntPtr value)
    {
        var result = Function<ReferenceFn>(21)(_env, value); Check("保留 Java 引用"); Require(result, "Java 全局引用"); _globals.Add(result); return result;
    }
    private void DeleteLocal(IntPtr value) { if (value != IntPtr.Zero) Function<DeleteReferenceFn>(23)(_env, value); }
    private void Check(string stage)
    {
        if (Function<ExceptionCheckFn>(228)(_env) == 0) return;
        Function<ExceptionDescribeFn>(16)(_env); // Prints and clears the pending exception before any subsequent JNI operation.
        throw new InvalidOperationException(stage + "发生 Java 异常，请查看本次内嵌 JVM 日志。");
    }
    private static IntPtr Require(IntPtr value, string name) => value != IntPtr.Zero ? value : throw new InvalidOperationException(name + "返回空引用。");

    private int WriteVmDiagnostic(IntPtr stream, IntPtr format, IntPtr arguments)
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            const int capacity = 65536;
            buffer = Marshal.AllocHGlobal(capacity);
            // A negative result can mean a formatting failure as well as truncation. Never read
            // uninitialized allocation contents into diagnostics in either case.
            Marshal.Copy(new byte[capacity], 0, buffer, capacity);
            var count = _vsnprintf(buffer, (UIntPtr)(capacity - 1), format, arguments);
            var length = count < 0 ? capacity - 1 : Math.Min(count, capacity - 1);
            Marshal.WriteByte(buffer, length, 0);
            var bytes = new byte[length]; Marshal.Copy(buffer, bytes, 0, length);
            if (count < 0)
            {
                var terminator = Array.IndexOf(bytes, (byte)0);
                if (terminator >= 0) Array.Resize(ref bytes, terminator);
            }
            _log(_platformEncoding.GetString(bytes).TrimEnd('\r', '\n') + (count < 0 ? " [过长 JVM 诊断已截断]" : ""));
            return bytes.Length;
        }
        catch { return 0; } // No exception is allowed to cross a reverse-P/Invoke callback boundary.
        finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
    }

    private sealed class NativeMemory(IntPtr pointer) : IDisposable
    {
        public IntPtr Pointer { get; } = pointer;
        public void Dispose() => Marshal.FreeHGlobal(Pointer);
    }
    private static NativeMemory Values(Value[] values)
    {
        var pointer = Marshal.AllocHGlobal(Math.Max(1, values.Length * 8));
        for (var i = 0; i < values.Length; i++) Marshal.StructureToPtr(values[i], IntPtr.Add(pointer, i * 8), false);
        return new(pointer);
    }
    private static NativeMemory ModifiedUtf8(string value)
    {
        // JNI names/descriptors use modified UTF-8; supplementary codepoints encode both UTF-16 surrogates.
        var bytes = new List<byte>();
        foreach (var ch in value)
        {
            if (ch is > '\0' and < '\u0080') bytes.Add((byte)ch);
            else if (ch < '\u0800') { bytes.Add((byte)(0xc0 | ch >> 6)); bytes.Add((byte)(0x80 | ch & 0x3f)); }
            else { bytes.Add((byte)(0xe0 | ch >> 12)); bytes.Add((byte)(0x80 | ch >> 6 & 0x3f)); bytes.Add((byte)(0x80 | ch & 0x3f)); }
        }
        bytes.Add(0); var pointer = Marshal.AllocHGlobal(bytes.Count); Marshal.Copy(bytes.ToArray(), 0, pointer, bytes.Count); return new(pointer);
    }
}
