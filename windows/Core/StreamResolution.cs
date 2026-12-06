namespace XboxRemoteLAN.Core;

public sealed record StreamResolution(string Label, string Alias, int Width, int Height)
{
    public static StreamResolution Maximum { get; } = new("Máxima · 1440p", "1440", 2560, 1440);
    public static StreamResolution FullHd { get; } = new("1080p", "1080HQ", 1920, 1080);
    public static StreamResolution Hd { get; } = new("720p", "720HQ", 1280, 720);
    public static IReadOnlyList<StreamResolution> Options { get; } =
        Array.AsReadOnly(new[] { Maximum, FullHd, Hd });
}
