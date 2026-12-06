using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace XboxRemoteLAN;

internal sealed class NvidiaSuperResolution : IDisposable
{
    public const int InputWidth = 1920, InputHeight = 1080, OutputWidth = 2560, OutputHeight = 1440;
    private readonly StringBuilder error = new(512);
    private readonly nint library;
    private readonly ProcessFrame process;
    private readonly Destroy destroy;
    private nint engine;

    public NvidiaSuperResolution()
    {
        string? runtime = FindRuntime();
        if (runtime is null)
            throw new InvalidOperationException("DLSS SR · falta el modelo NVIDIA");
        string work = Path.Combine(XboxAccount.DataDirectory, "Dlss");
        Directory.CreateDirectory(work);
        library = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "XboxDlss.dll"),
            typeof(NvidiaSuperResolution).Assembly, DllImportSearchPath.System32 | DllImportSearchPath.UseDllDirectoryForDependencies);
        try
        {
            process = Export<ProcessFrame>("DlssProcess");
            destroy = Export<Destroy>("DlssDestroy");
            engine = Export<Create>("DlssCreate")(work, runtime, error, (uint)error.Capacity);
            if (engine == 0) throw Failure();
        }
        catch { NativeLibrary.Free(library); throw; }
    }

    public void Process(nint source, nint output, bool reset)
    {
        error.Clear();
        if (process(engine, source, output, reset ? 1 : 0, error, (uint)error.Capacity) == 0)
            throw Failure();
    }

    public void Dispose()
    {
        if (engine == 0) return;
        destroy(engine);
        engine = 0;
        NativeLibrary.Free(library);
    }

    private InvalidOperationException Failure() => new($"DLSS SR · {error}");

    private T Export<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    private static string? FindRuntime()
    {
        string? configured = Environment.GetEnvironmentVariable("XBOX_REMOTE_LAN_DLSS_RUNTIME");
        if (!string.IsNullOrEmpty(configured))
            return HasModel(configured) ? configured : null;
        string packaged = Path.Combine(AppContext.BaseDirectory, "NvidiaDlss");
        if (HasModel(packaged)) return packaged;

        string versions = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Veyra (NVIDIA)", "versions");
        if (!Directory.Exists(versions)) return null;
        return Directory.EnumerateDirectories(versions)
            .Select(path => (Path: path, Version: Version.TryParse(Path.GetFileName(path), out var version) ? version : null))
            .Where(candidate => candidate.Version is not null)
            .OrderByDescending(candidate => candidate.Version)
            .Select(candidate => Path.Combine(candidate.Path, "runtime", "experimental"))
            .FirstOrDefault(HasModel);
    }

    private static bool HasModel(string path) =>
        Path.IsPathFullyQualified(path) && File.Exists(Path.Combine(path, "nvngx_dlss.dll"));

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Create([MarshalAs(UnmanagedType.LPWStr)] string work,
        [MarshalAs(UnmanagedType.LPWStr)] string runtime, [MarshalAs(UnmanagedType.LPStr)] StringBuilder error, uint capacity);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ProcessFrame(nint engine, nint input, nint output, int reset,
        [MarshalAs(UnmanagedType.LPStr)] StringBuilder error, uint capacity);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Destroy(nint engine);
}
