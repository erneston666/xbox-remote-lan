using System.IO;
using System.Runtime.InteropServices;

namespace XboxRemoteLAN;

// NVIDIA Maxine VFX Video Frame Generation. All CUDA work is serialized by the caller.
internal sealed class NvidiaFrameGenerator : IDisposable
{
    internal const string RuntimeVariable = "XBOX_REMOTE_LAN_NVIDIA_VFX";
    private const uint Rgba = 6, U8 = 1, Chunky = 0, Cpu = 0, Gpu = 1;
    private const int ImageDescriptorBytes = 128;
    private readonly List<nint> libraries = [];
    private readonly nint[] gpuImages = new nint[3];
    private readonly nint[] hostImages = new nint[3];
    private readonly uint width, height;
    private nint cv, vfx, context, stream, effect;
    private int device;
    public int Multiplier { get; }

    public NvidiaFrameGenerator(string directory, int width, int height, int multiplier = 2)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(multiplier, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(multiplier, 4);
        Multiplier = multiplier;
        this.width = checked((uint)width);
        this.height = checked((uint)height);
        try
        {
            Load(directory, "cudart64_12.dll");
            cv = Load(directory, "NVCVImage.dll");
            Load(directory, "nvngxruntime.dll");
            vfx = Load(directory, "NVVideoEffects.dll");
            Load(directory, "nvVFXVideoFrameGeneration.dll");
            Check(cuInit(0), "CUDA");
            Check(cuDeviceGet(out device, 0), "GPU NVIDIA");
            Check(cuDevicePrimaryCtxRetain(out context, device), "contexto CUDA");
            WithContext(Initialize);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Generate(nint previous, nint current, nint output)
    {
        WithContext(() =>
        {
            var init = Bind<ImageInit>(cv, "NvCVImage_Init");
            var transfer = Bind<ImageTransfer>(cv, "NvCVImage_Transfer");
            Wrap(0, previous);
            Wrap(1, current);
            Check(transfer(hostImages[0], gpuImages[0], 1, stream, 0), "subida del fotograma anterior");
            Check(transfer(hostImages[1], gpuImages[1], 1, stream, 0), "subida del fotograma actual");
            var set = Bind<EffectSetInteger>(vfx, "NvVFX_SetU32");
            var run = Bind<EffectRun>(vfx, "NvVFX_Run");
            int bytes = checked((int)(width * height * 4));
            try
            {
                for (int index = 1; index < Multiplier; index++)
                {
                    Wrap(2, output + (index - 1) * bytes);
                    Check(set(effect, "FrameIndex", (uint)index), "índice de interpolación");
                    Check(run(effect, 0), "generación NVIDIA");
                    Check(transfer(gpuImages[2], hostImages[2], 1, stream, 0), "lectura del fotograma generado");
                    Check(cuStreamSynchronize(stream), "sincronización CUDA");
                }
            }
            finally
            {
                cuStreamSynchronize(stream);
            }

            void Wrap(int index, nint pixels) => Check(
                init(hostImages[index], width, height, checked((int)width * 4), pixels, Rgba, U8, Chunky, Cpu),
                "búfer RGBA");
        });
    }

    private void Initialize()
    {
        Check(cuStreamCreate(out stream, 0), "flujo CUDA");
        Check(Bind<EffectCreate>(vfx, "NvVFX_CreateEffect")("VideoFrameGeneration", out effect), "NVIDIA VFG");
        Check(Bind<EffectSetPointer>(vfx, "NvVFX_SetCudaStream")(effect, "CudaStream", stream), "CUDA en VFG");
        var set = Bind<EffectSetInteger>(vfx, "NvVFX_SetU32");
        Check(set(effect, "InputWidth", width), "ancho");
        Check(set(effect, "InputHeight", height), "alto");
        Check(set(effect, "Mode", 0), "calidad Low");

        var create = Bind<ImageCreate>(cv, "NvCVImage_Create");
        for (int i = 0; i < gpuImages.Length; i++)
        {
            hostImages[i] = Marshal.AllocHGlobal(ImageDescriptorBytes);
            Check(create(width, height, Rgba, U8, Chunky, Gpu, 1, out gpuImages[i]), "imagen CUDA");
        }
        var setImage = Bind<EffectSetPointer>(vfx, "NvVFX_SetImage");
        Check(setImage(effect, "SrcImage0", gpuImages[0]), "origen anterior");
        Check(setImage(effect, "SrcImage1", gpuImages[1]), "origen actual");
        Check(Bind<StatusHandle>(vfx, "NvVFX_Load")(effect), "modelo NVIDIA");
        Check(setImage(effect, "DstImage0", gpuImages[2]), "destino");
        Check(set(effect, "FrameMultiplier", (uint)Multiplier), $"interpolación {Multiplier}×");
    }

    public void Dispose()
    {
        if (context != 0)
        {
            WithContext(() =>
            {
                if (stream != 0) cuStreamSynchronize(stream);
                if (effect != 0) Bind<DestroyHandle>(vfx, "NvVFX_DestroyEffect")(effect);
                foreach (nint image in gpuImages)
                    if (image != 0) Bind<DestroyHandle>(cv, "NvCVImage_Destroy")(image);
                if (stream != 0) cuStreamDestroy(stream);
            });
            cuDevicePrimaryCtxRelease(device);
            context = 0;
        }
        foreach (nint image in hostImages)
            if (image != 0) Marshal.FreeHGlobal(image);
        Array.Clear(hostImages);
        for (int index = libraries.Count - 1; index >= 0; index--)
            NativeLibrary.Free(libraries[index]);
        libraries.Clear();
    }

    private nint Load(string directory, string filename)
    {
        var handle = NativeLibrary.Load(Path.Combine(directory, filename), typeof(NvidiaFrameGenerator).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.SafeDirectories);
        libraries.Add(handle);
        return handle;
    }

    private void WithContext(Action action)
    {
        Check(cuCtxPushCurrent(context), "activar CUDA");
        try { action(); }
        finally { cuCtxPopCurrent(out _); }
    }

    private static T Bind<T>(nint library, string export) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, export));

    private static void Check(int status, string operation)
    {
        if (status != 0)
            throw new InvalidOperationException($"NVIDIA VFG · {operation} ({status}).");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EffectCreate([MarshalAs(UnmanagedType.LPStr)] string name, out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EffectSetInteger(nint handle, [MarshalAs(UnmanagedType.LPStr)] string name, uint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EffectSetPointer(nint handle, [MarshalAs(UnmanagedType.LPStr)] string name, nint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StatusHandle(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DestroyHandle(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EffectRun(nint handle, int async);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ImageCreate(uint width, uint height, uint format, uint type, uint layout, uint memory,
        uint alignment, out nint image);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ImageInit(nint image, uint width, uint height, int pitch, nint pixels,
        uint format, uint type, uint layout, uint memory);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ImageTransfer(nint source, nint destination, float scale, nint stream, nint temporary);

    [DllImport("nvcuda.dll")] private static extern int cuInit(uint flags);
    [DllImport("nvcuda.dll")] private static extern int cuDeviceGet(out int device, int ordinal);
    [DllImport("nvcuda.dll")] private static extern int cuDevicePrimaryCtxRetain(out nint context, int device);
    [DllImport("nvcuda.dll", EntryPoint = "cuDevicePrimaryCtxRelease_v2")] private static extern int cuDevicePrimaryCtxRelease(int device);
    [DllImport("nvcuda.dll", EntryPoint = "cuCtxPushCurrent_v2")] private static extern int cuCtxPushCurrent(nint context);
    [DllImport("nvcuda.dll", EntryPoint = "cuCtxPopCurrent_v2")] private static extern int cuCtxPopCurrent(out nint context);
    [DllImport("nvcuda.dll")] private static extern int cuStreamCreate(out nint stream, uint flags);
    [DllImport("nvcuda.dll")] private static extern int cuStreamSynchronize(nint stream);
    [DllImport("nvcuda.dll", EntryPoint = "cuStreamDestroy_v2")] private static extern int cuStreamDestroy(nint stream);
}
