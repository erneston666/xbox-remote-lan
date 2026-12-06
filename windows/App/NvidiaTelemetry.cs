using System.Runtime.InteropServices;
using System.Text;

namespace XboxRemoteLAN;

public partial class MainWindow
{
    private bool samplingGpu;

    private async Task RefreshGpuStatsAsync()
    {
        if (samplingGpu) return;
        samplingGpu = true;
        try { GpuStats.Text = await Task.Run(NvidiaTelemetry.Read); }
        finally { samplingGpu = false; }
    }
}

internal static class NvidiaTelemetry
{
    private const string Nvml = "nvml.dll";

    public static string Read()
    {
        try
        {
            if (nvmlInit_v2() != 0) return "GPU · sin datos";
            try
            {
                if (nvmlDeviceGetHandleByIndex_v2(0, out nint device) != 0) return "GPU · sin datos";
                var name = new StringBuilder(96);
                string model = nvmlDeviceGetName(device, name, (uint)name.Capacity) == 0 ? name.ToString() : "GPU NVIDIA";
                string usage = nvmlDeviceGetUtilizationRates(device, out var rates) == 0 ? $"{rates.Gpu} %" : "— %";
                string temperature = nvmlDeviceGetTemperature(device, 0, out uint degrees) == 0 ? $"{degrees} °C" : "— °C";
                return $"{model}  ·  Uso {usage}  ·  {temperature}";
            }
            finally { nvmlShutdown(); }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return "GPU · sin datos";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [DllImport(Nvml, CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlInit_v2();
    [DllImport(Nvml, CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlShutdown();
    [DllImport(Nvml, CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [DllImport(Nvml, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int nvmlDeviceGetName(nint device, StringBuilder name, uint length);
    [DllImport(Nvml, CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetUtilizationRates(nint device, out Utilization rates);
    [DllImport(Nvml, CallingConvention = CallingConvention.Cdecl)] private static extern int nvmlDeviceGetTemperature(nint device, uint sensor, out uint degrees);
}
