namespace XboxRemoteLAN.Core;

public readonly record struct LinkActivity(double? Download, double? Upload, double? PingMs);

public sealed record LinkSample(string PairId, string Address, double Timestamp, ulong? Received,
    ulong? Sent, double? PingMs, double? EstimatedDownload)
{
    public LinkActivity Since(LinkSample? previous)
    {
        if (previous is null || PairId != previous.PairId || Address != previous.Address)
            return new(null, null, PingMs);

        double seconds = Timestamp - previous.Timestamp;
        if (!double.IsFinite(seconds) || seconds <= 0 ||
            Received < previous.Received || Sent < previous.Sent)
            return new(null, null, PingMs);

        return new(Rate(Received, previous.Received), Rate(Sent, previous.Sent), PingMs);

        double? Rate(ulong? current, ulong? earlier)
        {
            if (current is not { } end || earlier is not { } start)
                return null;
            double rate = (end - start) * 8d / seconds;
            return double.IsFinite(rate) ? rate : null;
        }
    }
}

public sealed record SpeedTestResult(LinkActivity Average, double PeakDownload,
    double? EstimatedDownload, double Seconds);

public sealed class LanSpeedTest
{
    private readonly LinkSample first;
    private LinkSample latest;
    private double peak;
    private double? estimate;
    private double latencyTotal;
    private int latencyCount;
    private bool interrupted;

    public LanSpeedTest(LinkSample first)
    {
        this.first = latest = first;
        RecordOptionalMetrics(first);
    }

    public bool Add(LinkSample sample)
    {
        if (interrupted)
            return false;
        if (sample.Since(latest).Download is not { } download)
        {
            interrupted = true;
            return false;
        }

        peak = Math.Max(peak, download);
        RecordOptionalMetrics(sample);
        latest = sample;
        return true;
    }

    public SpeedTestResult? Result
    {
        get
        {
            double seconds = latest.Timestamp - first.Timestamp;
            if (interrupted || seconds < 10)
                return null;
            return new(latest.Since(first) with { PingMs = latencyCount == 0 ? null : latencyTotal / latencyCount },
                peak, estimate, seconds);
        }
    }

    private void RecordOptionalMetrics(LinkSample sample)
    {
        if (sample.EstimatedDownload is { } capacity && double.IsFinite(capacity) && capacity > 0)
            estimate = capacity;
        if (sample.PingMs is { } latency && double.IsFinite(latency) && latency >= 0)
        {
            latencyTotal += latency;
            latencyCount++;
        }
    }
}
