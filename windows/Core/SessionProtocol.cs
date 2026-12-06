using System.Text.RegularExpressions;

namespace XboxRemoteLAN.Core;

public static partial class SessionProtocol
{
    public const string ClientOs = "windows";
    public const string DeviceInfo = """
        {"appInfo":{"env":{"clientAppId":"www.xbox.com","clientAppType":"browser","clientAppVersion":"21.1.98","clientSdkVersion":"8.5.3","httpEnvironment":"prod","sdkInstallId":""}},"dev":{"hw":{"make":"Microsoft","model":"unknown","sdktype":"web"},"os":{"name":"windows","ver":"22631.2715","platform":"desktop"},"displayInfo":{"dimensions":{"widthInPixels":1920,"heightInPixels":1080},"pixelDensity":{"dpiX":2,"dpiY":2}},"browser":{"browserName":"chrome","browserVersion":"119.0"}}}
        """;

    public static bool IsHomePath(string? path) => path is not null && HomePathPattern().IsMatch(path);
    public static string? Diagnostic(string? value) =>
        value is not null && DiagnosticPattern().IsMatch(value) ? value : null;

    [GeneratedRegex(@"\Av5/sessions/home/[A-Za-z0-9_-]+\z")]
    private static partial Regex HomePathPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,48}\z")]
    private static partial Regex DiagnosticPattern();
}
