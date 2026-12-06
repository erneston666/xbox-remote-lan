namespace XboxRemoteLAN.Core;

public readonly record struct FrameSample(double Seconds, ulong? Incoming, ulong? Presented)
{
    public (double? Incoming, double? Presented) Since(FrameSample? previous)
    {
        if (previous is not { } baseline)
            return (null, null);
        double elapsed = Seconds - baseline.Seconds;
        if (!double.IsFinite(elapsed) || elapsed <= 0)
            return (null, null);
        return (Rate(Incoming, baseline.Incoming), Rate(Presented, baseline.Presented));

        double? Rate(ulong? value, ulong? prior) =>
            value is { } current && prior is { } earlier && current >= earlier
                ? (current - earlier) / elapsed
                : null;
    }
}
