using XboxRemoteLAN.Core;

var route = new LanRoute("192.168.1.5");
Check(LanRoute.IsPrivateAddress("172.31.0.1"), "Private address");
Check(!LanRoute.IsPrivateAddress("192.168.001.5"), "Noncanonical address");
Check(!LanRoute.IsPrivateAddress("8.8.8.8"), "Public address");
Check(route.Allows("192.168.1.5", "prflx", "udp"), "Direct route");
Check(!route.Allows("192.168.1.6", "host", "udp"), "Manual route mismatch");
const string candidate = "candidate:1 1 UDP 1 192.168.1.6 9011 typ host";
Check(route.FilterAnswer($"v=0\r\na={candidate}\r\na=end-of-candidates\r\n") == "v=0\r\n", "SDP filter");
var forced = route.Candidates([new(candidate)], []);
Check(forced.Count == 2 && forced[0].Sdp.Contains("192.168.1.5 9011") &&
    forced[1].Sdp.Contains("192.168.1.5 9002"), "Manual UDP ports");

var frame = new GamepadFrame(0x8014, 1, -1, 0.5f, -0.5f, 0.5f, 1);
byte[] expected = Convert.FromHexString("020004030201000000000000F83F01001480FF7F0180004000C0FF7FFFFF90103F0000000000");
Check(InputPacket.Report(0x01020304, 1.5, frame).AsSpan().SequenceEqual(expected), "Physical gamepad bytes");
Check(Convert.ToHexString(InputPacket.Metadata(1.5)) == "080000000000000000000000F83F00", "Metadata without touch points");
Check(InputPacket.Report(1, 0, default).AsSpan(15).IndexOfAnyExcept((byte)0) == -1, "Neutral gamepad bytes");
var first = new LinkSample("pair", "192.168.1.5", 0, 100, 50, 4, null);
var middle = first with { Timestamp = 2, Received = 500, Sent = 150, PingMs = null };
var last = first with { Timestamp = 10, Received = 900, Sent = 450, PingMs = 6, EstimatedDownload = 4000 };
var test = new LanSpeedTest(first);
Check(test.Add(middle) && test.Result is null && test.Add(last) &&
    test.Result == new SpeedTestResult(new LinkActivity(640, 320, 5), 1600, 4000, 10),
    "Weighted speed test");
var changed = new LanSpeedTest(first);
Check(!changed.Add(middle with { PairId = "new" }) && changed.Result is null, "Cancel on route change");
Check((middle with { Sent = 10 }).Since(first).Download is null, "Reset baselines on counter decrease");
var auto = new LanRoute();
Check(auto.Candidates([
    new("a=" + candidate, "1"), new(candidate.Replace(" UDP ", " TCP ")),
    new(candidate.Replace("192.168.1.6", "8.8.8.8")), new(candidate.Replace("typ host", "typ relay")),
    new(candidate, Index: -1), new(candidate.Replace("9011", "0"))
], []).SequenceEqual([new IceCandidate(candidate, "1")]), "Automatic ICE filter");
var overridden = route.Candidates([], [("203.0.113.10", 45555), ("192.168.1.6", 0)]);
Check(overridden.Count == 2 && overridden.Any(value => value.Sdp.Contains("192.168.1.5 45555")), "Manual advertised endpoints");
var optional = new LanSpeedTest(first with { Sent = null, PingMs = null });
Check(optional.Add(last with { Sent = null, PingMs = null }) &&
    optional.Result is { Average.Upload: null, Average.PingMs: null }, "Unavailable metrics");
Check(SessionProtocol.IsHomePath("v5/sessions/home/1a23-B4") &&
    new[] { "v5/sessions/cloud/1", "v5/sessions/home/../v6", "v5/sessions/home/1?filter=public",
        "v5/sessions/home/", "https://example.com/other" }.All(path => !SessionProtocol.IsHomePath(path)),
    "Session path verification");
Check(SessionProtocol.Diagnostic("WaitingForResources") == "WaitingForResources" &&
    SessionProtocol.Diagnostic("1234") == "1234" && SessionProtocol.Diagnostic(new string('a', 49)) is null &&
    SessionProtocol.Diagnostic("https://example.com/private") is null, "Short diagnostics");
using var device = System.Text.Json.JsonDocument.Parse(SessionProtocol.DeviceInfo);
var display = device.RootElement.GetProperty("dev");
var dimensions = display.GetProperty("displayInfo").GetProperty("dimensions");
Check(StreamResolution.Options.Select(resolution => resolution.Alias).SequenceEqual(["1440", "1080HQ", "720HQ"]) &&
    dimensions.GetProperty("widthInPixels").GetInt32() == 1920 && dimensions.GetProperty("heightInPixels").GetInt32() == 1080 &&
    display.GetProperty("os").GetProperty("name").GetString() == SessionProtocol.ClientOs, "Fixed session profile");
var frameBaseline = new FrameSample(3, 120, 119);
Check(new FrameSample(4, 180, 237).Since(frameBaseline) == (60d, 118d), "Independent input and output FPS");
Check(new FrameSample(4, 0, 179).Since(frameBaseline) == (null, 60d), "Reset incoming frame count");
Check(new FrameSample(3, 180, 237).Since(frameBaseline) == (null, null), "Reject zero FPS interval");
Check(new FrameSample(4, null, 179).Since(frameBaseline) == (null, 60d), "Missing input FPS");
Console.WriteLine("23 comprobaciones superadas.");

static void Check(bool passed, string name)
{
    if (!passed)
        throw new InvalidOperationException(name);
}
