using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace XboxRemoteLAN;

public partial class MainWindow
{
    private sealed record VideoEffects(int Id, int Width, int Height, NvidiaSuperResolution? Upscaler,
        NvidiaFrameGenerator? Generator, CoreWebView2SharedBuffer Buffer)
    {
        public int Multiplier => Generator?.Multiplier ?? 1;
        public string Label => Upscaler is null ? $"NVIDIA FG {Multiplier}×"
            : Generator is null ? "DLSS SR · 1440p" : $"DLSS SR · 1440p + FG {Multiplier}×";
    }

    private VideoEffects? videoEffects;
    private Task? generatingFrame;
    private bool changingVideoEffects, stoppingFrameGeneration;
    private int videoWidth, videoHeight, nextVideoEffectId;

    private bool IsDlssInput => videoWidth == NvidiaSuperResolution.InputWidth &&
        videoHeight == NvidiaSuperResolution.InputHeight;

    private async void FrameGenerationClick(object sender, RoutedEventArgs e) => await ToggleFrameGenerationAsync();
    private async void SuperResolutionClick(object sender, RoutedEventArgs e) => await ToggleSuperResolutionAsync();

    private Task ToggleFrameGenerationAsync()
    {
        int current = videoEffects?.Multiplier ?? 1;
        return ChangeVideoEffectsAsync(videoEffects?.Upscaler is not null, current == 4 ? 1 : current + 1);
    }

    private Task ToggleSuperResolutionAsync() =>
        ChangeVideoEffectsAsync(videoEffects?.Upscaler is null, videoEffects?.Multiplier ?? 1);

    private async Task ChangeVideoEffectsAsync(bool upscale, int multiplier)
    {
        if (changingVideoEffects || stoppingFrameGeneration || !playing || (upscale && !IsDlssInput))
            return;

        changingVideoEffects = true;
        UpdateButtons();
        int width = videoWidth, height = videoHeight;
        var currentSession = operation;
        NvidiaSuperResolution? upscaler = null;
        NvidiaFrameGenerator? generator = null;
        try
        {
            await StopFrameGenerationAsync();
            if ((!upscale && multiplier == 1) || !playing || currentSession?.IsCancellationRequested != false)
                return;

            int outputWidth = upscale ? NvidiaSuperResolution.OutputWidth : width;
            int outputHeight = upscale ? NvidiaSuperResolution.OutputHeight : height;
            EffectsStatus.Text = upscale ? "DLSS SR · cargando modelo…" : $"NVIDIA FG {multiplier}× · cargando modelo…";
            if (upscale)
                upscaler = await Task.Run(() => new NvidiaSuperResolution());
            if (multiplier > 1)
            {
                string directory = Environment.GetEnvironmentVariable(NvidiaFrameGenerator.RuntimeVariable)
                    ?? Path.Combine(AppContext.BaseDirectory, "NvidiaVfx");
                if (!Path.IsPathFullyQualified(directory) || !File.Exists(Path.Combine(directory, "nvVFXVideoFrameGeneration.dll")))
                    throw new InvalidOperationException("NVIDIA FG · falta el runtime VFX");
                generator = await Task.Run(() => new NvidiaFrameGenerator(directory, outputWidth, outputHeight, multiplier));
            }

            if (operation != currentSession || currentSession.IsCancellationRequested ||
                !playing || width != videoWidth || height != videoHeight)
                return;
            int id = ++nextVideoEffectId;
            var buffer = media.ShareFrameBuffer(id, width, height, outputWidth, outputHeight, multiplier, upscale);
            var effects = new VideoEffects(id, width, height, upscaler, generator, buffer);
            videoEffects = effects;
            upscaler = null;
            generator = null;
            EffectsStatus.Text = $"{effects.Label} · esperando salida";
            FrameGenerationButton.Content = multiplier < 4 ? $"NVIDIA FG {multiplier + 1}×" : "Desactivar NVIDIA FG";
            SuperResolutionButton.Content = upscale ? "Desactivar DLSS SR" : "DLSS SR 1440p";
        }
        catch (Exception error) when (error is InvalidOperationException or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException or COMException or IOException or UnauthorizedAccessException)
        {
            EffectsStatus.Text = error is InvalidOperationException ? error.Message : "Procesamiento NVIDIA · runtime no disponible";
        }
        finally
        {
            try { await DisposeVideoEffectsAsync(upscaler, generator); }
            finally
            {
                changingVideoEffects = false;
                UpdateButtons();
            }
        }
    }

    private void QueueFrameGeneration(JsonElement data)
    {
        if (!playing || videoEffects is not { } effects || generatingFrame is { IsCompleted: false } ||
            !data.TryGetProperty("id", out var id) || !id.TryGetInt32(out int currentId) || currentId != effects.Id ||
            !data.TryGetProperty("slot", out var slotValue) || !slotValue.TryGetInt32(out int slot) ||
            slot is < 0 or > 1)
            return;
        bool reset = data.TryGetProperty("reset", out var resetValue) && resetValue.ValueKind == JsonValueKind.True;
        generatingFrame = CompleteFrameGenerationAsync(effects, effects.Buffer.Buffer, slot, reset);
    }

    private async Task CompleteFrameGenerationAsync(VideoEffects effects, nint address, int slot, bool reset)
    {
        try
        {
            bool interpolated = await Task.Run(() => ProcessVideoFrame(effects, address, slot, reset));
            if (videoEffects != effects || !playing)
                return;
            media.Send("fgResult", new { id = effects.Id, interpolated });
            EffectsStatus.Text = $"{effects.Label} · activo";
        }
        catch (Exception error) when (error is InvalidOperationException or ExternalException)
        {
            if (videoEffects != effects)
                return;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (videoEffects != effects)
                    return;
                await StopFrameGenerationAsync();
                EffectsStatus.Text = error is InvalidOperationException ? error.Message : "Procesamiento NVIDIA · error";
            });
        }
    }

    private static bool ProcessVideoFrame(VideoEffects effects, nint address, int slot, bool reset)
    {
        int inputBytes = checked(effects.Width * effects.Height * 4);
        nint current = address + slot * inputBytes;
        nint previous = address + (1 - slot) * inputBytes;
        int generated = effects.Multiplier - 1;
        if (effects.Upscaler is not { } upscaler)
        {
            effects.Generator!.Generate(previous, current, address + (2 + slot * generated) * inputBytes);
            return true;
        }

        int outputBytes = NvidiaSuperResolution.OutputWidth * NvidiaSuperResolution.OutputHeight * 4;
        nint bank = address + 2 * inputBytes + slot * effects.Multiplier * outputBytes;
        nint original = bank + generated * outputBytes;
        upscaler.Process(current, original, reset);
        if (effects.Generator is not { } generator || reset)
            return false;

        nint priorOriginal = address + 2 * inputBytes + ((1 - slot) * effects.Multiplier + generated) * outputBytes;
        generator.Generate(priorOriginal, original, bank);
        return true;
    }

    private async Task StopFrameGenerationAsync()
    {
        if (videoEffects is not { } effects)
            return;
        stoppingFrameGeneration = true;
        videoEffects = null;
        UpdateButtons();
        try
        {
            media.Send("fgOff", effects.Id);
        }
        finally
        {
            EffectsStatus.Text = "Vídeo original";
            FrameGenerationButton.Content = "NVIDIA FG 2×";
            SuperResolutionButton.Content = "DLSS SR 1440p";
            try
            {
                if (generatingFrame is { } task)
                    await task;
                await DisposeVideoEffectsAsync(effects.Upscaler, effects.Generator);
            }
            finally
            {
                effects.Buffer.Dispose();
                generatingFrame = null;
                stoppingFrameGeneration = false;
                UpdateButtons();
            }
        }
    }

    private static Task DisposeVideoEffectsAsync(NvidiaSuperResolution? upscaler, NvidiaFrameGenerator? generator)
    {
        if (upscaler is null && generator is null) return Task.CompletedTask;
        return Task.Run(() =>
        {
            try { generator?.Dispose(); }
            finally { upscaler?.Dispose(); }
        });
    }
}
