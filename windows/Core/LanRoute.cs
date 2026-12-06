using System.Globalization;

namespace XboxRemoteLAN.Core;

public sealed record IceCandidate(string Sdp, string Mid = "0", int Index = 0);

public sealed class LanRoute
{
    public LanRoute(string? manualAddress = null)
    {
        if (manualAddress is not null && !IsPrivateAddress(manualAddress))
            throw new ArgumentException("Introduce una IPv4 privada válida.", nameof(manualAddress));
        ManualAddress = manualAddress;
    }

    public string? ManualAddress { get; }

    public static bool IsPrivateAddress(string address)
    {
        var parts = address.Split('.');
        if (parts.Length != 4)
            return false;

        Span<byte> octets = stackalloc byte[4];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out octets[i]) ||
                octets[i].ToString(CultureInfo.InvariantCulture) != parts[i])
                return false;
        }

        return octets[0] == 10 || (octets[0] == 172 && octets[1] is >= 16 and <= 31)
            || (octets[0] == 192 && octets[1] == 168);
    }

    public bool Allows(string address, string type, string protocol) =>
        protocol.Equals("udp", StringComparison.OrdinalIgnoreCase) &&
        type is "host" or "prflx" && IsPrivateAddress(address) &&
        (ManualAddress is null || address == ManualAddress);

    public string FilterAnswer(string answer) => string.Join('\n', answer.Split('\n').Where(line =>
        line.Trim() != "a=end-of-candidates" &&
        (!line.StartsWith("a=candidate:", StringComparison.Ordinal) || AllowsCandidate(line[2..]))));

    public IReadOnlyList<IceCandidate> Candidates(IEnumerable<IceCandidate> response,
        IEnumerable<(string Address, int Port)> advertisedEndpoints, string answer = "")
    {
        var signaled = response.Where(candidate => candidate.Index >= 0)
            .Select(candidate => candidate.Sdp.StartsWith("a=", StringComparison.Ordinal)
                ? candidate with { Sdp = candidate.Sdp[2..] } : candidate)
            .Where(candidate => candidate.Sdp.StartsWith("candidate:", StringComparison.Ordinal))
            .ToArray();
        var result = signaled.Where(candidate => AllowsCandidate(candidate.Sdp)).ToList();
        var endpoints = new HashSet<(string Address, int Port)>();
        foreach (var (address, port) in advertisedEndpoints)
            endpoints.Add((ManualAddress ?? address, port));

        if (ManualAddress is { } manual)
        {
            var hostLines = signaled.Select(candidate => candidate.Sdp)
                .Concat(answer.Split('\n')
                    .Where(line => line.StartsWith("a=candidate:", StringComparison.Ordinal))
                    .Select(line => line[2..]));
            foreach (var line in hostLines)
            {
                if (ParseUdp(line) is { } host && host.Type == "host")
                    endpoints.Add((manual, host.Port));
            }
            endpoints.Add((manual, 9002));
        }

        var target = signaled.FirstOrDefault();
        foreach (var (address, port) in endpoints)
        {
            if (port is >= 1 and <= 65535 && Allows(address, "host", "udp"))
            {
                var sdp = FormattableString.Invariant(
                    $"candidate:{100 + result.Count} 1 UDP 2130706431 {address} {port} typ host");
                result.Add(new IceCandidate(sdp, target?.Mid ?? "0", target?.Index ?? 0));
            }
        }
        return result;
    }

    private bool AllowsCandidate(string sdp) =>
        ParseUdp(sdp) is { } candidate && Allows(candidate.Address, candidate.Type, "udp");

    private static (string Address, int Port, string Type)? ParseUdp(string sdp)
    {
        var fields = sdp.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 8 || !fields[0].StartsWith("candidate:", StringComparison.Ordinal) ||
            fields[1] != "1" || !fields[2].Equals("udp", StringComparison.OrdinalIgnoreCase) ||
            fields[6] != "typ" ||
            !int.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
            port is < 1 or > 65535)
            return null;
        return (fields[4], port, fields[7]);
    }
}
