using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace XboxRemoteLAN;

internal sealed record HomeAccess(Uri Origin, string Token);
internal sealed record XboxConsole(string Id, string Name, string Type, string Power)
{
    public string Label => $"{Name} · {Type} · {Power}";
}

internal sealed class XboxAccount
{
    private const string ClientId = "1f907974-e22b-4810-a9de-d9647380c97e";
    private const string Scope = "xboxlive.signin openid profile offline_access";
    private const string OAuth = "https://login.microsoftonline.com/consumers/oauth2/v2.0/";
    internal static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XboxRemoteLAN");
    private static readonly string TokenPath = Path.Combine(DataDirectory, "oauth.dat");
    internal static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
        DefaultRequestVersion = System.Net.HttpVersion.Version20,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
    };
    private UserToken? user;
    private HomeAccess? home;
    private DateTimeOffset homeExpiry;

    private sealed record UserToken(string Access, string Refresh, DateTimeOffset Expiry);
    internal sealed record DeviceCode(string UserCode, string Code, Uri VerificationUri, int Interval, int Expires);
    public bool IsLinked => user is not null;

    public async Task RestoreAsync()
    {
        if (File.Exists(TokenPath))
        {
            var encrypted = await File.ReadAllBytesAsync(TokenPath);
            user = JsonSerializer.Deserialize<UserToken>(ProtectedData.Unprotect(
                encrypted, null, DataProtectionScope.CurrentUser));
        }
    }

    public void Unlink()
    {
        File.Delete(TokenPath);
        user = null;
        home = null;
    }

    public async Task<DeviceCode> BeginAsync(CancellationToken cancellation)
    {
        var json = await FormAsync(OAuth + "devicecode", cancellation, ("client_id", ClientId), ("scope", Scope));
        var verification = new Uri(json.GetProperty("verification_uri").GetString()!);
        if (verification.Scheme != "https" || verification.UserInfo.Length != 0 ||
            verification.Host is not ("microsoft.com" or "www.microsoft.com" or "login.microsoftonline.com"))
            throw new InvalidDataException("Dirección de vinculación inesperada.");
        return new(json.GetProperty("user_code").GetString()!, json.GetProperty("device_code").GetString()!,
            verification, json.TryGetProperty("interval", out var interval) ? Math.Max(1, interval.GetInt32()) : 5,
            json.GetProperty("expires_in").GetInt32());
    }

    public async Task LinkAsync(DeviceCode code, CancellationToken cancellation)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(code.Expires);
        int interval = code.Interval;
        while (DateTimeOffset.UtcNow.AddSeconds(interval) < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), cancellation);
            var json = await FormAsync(OAuth + "token", cancellation,
                ("grant_type", "urn:ietf:params:oauth:grant-type:device_code"),
                ("client_id", ClientId), ("device_code", code.Code));
            switch (ReadString(json, "error"))
            {
                case "authorization_pending": continue;
                case "slow_down": interval += 5; continue;
                case null: await SaveAsync(json, cancellation); return;
                default: throw new InvalidOperationException("Microsoft rechazó la vinculación.");
            }
        }
        throw new TimeoutException("El código de vinculación caducó.");
    }

    public async Task<HomeAccess> HomeAsync(CancellationToken cancellation)
    {
        if (home is not null && homeExpiry > DateTimeOffset.UtcNow.AddMinutes(1))
            return home;
        var xsts = await XstsAsync("http://gssv.xboxlive.com/", cancellation);
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "https://xhome.gssv-play-prod.xboxlive.com/v2/login/user");
        request.Headers.Add("x-gssv-client", "XboxComBrowser");
        request.Content = JsonContent.Create(new { token = xsts.GetProperty("Token").GetString(), offeringId = "xhome" });
        var response = await JsonAsync(request, cancellation);
        var regions = response.GetProperty("offeringSettings").GetProperty("regions").EnumerateArray().ToArray();
        var region = regions.FirstOrDefault(value => value.TryGetProperty("isDefault", out var flag) &&
            flag.ValueKind == JsonValueKind.True);
        if (region.ValueKind == JsonValueKind.Undefined)
            region = regions.First();
        var origin = new Uri(region.GetProperty("baseUri").GetString()!);
        if (origin.Scheme != "https" || !origin.IdnHost.EndsWith(".xboxlive.com", StringComparison.OrdinalIgnoreCase) ||
            !origin.IsDefaultPort || origin.UserInfo.Length != 0 || origin.PathAndQuery != "/" ||
            origin.Fragment.Length != 0)
            throw new InvalidDataException("Destino de Xbox inesperado.");
        homeExpiry = DateTimeOffset.UtcNow.AddSeconds(response.GetProperty("durationInSeconds").GetInt32());
        return home = new(origin, response.GetProperty("gsToken").GetString()!);
    }

    public async Task<XboxConsole[]> ConsolesAsync(CancellationToken cancellation)
    {
        var access = await HomeAsync(cancellation);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(access.Origin, "/v6/servers/home?mr=50"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        request.Headers.Add("X-Gssv-Client", "XboxComBrowser");
        var result = (await JsonAsync(request, cancellation)).GetProperty("results");
        var consoles = ParseConsoles(result, "serverId", "deviceName");
        if (consoles.Length != 0)
            return consoles;

        var profile = await XstsAsync("http://xboxlive.com", cancellation);
        string? hash = profile.GetProperty("DisplayClaims").GetProperty("xui")[0].GetProperty("uhs").GetString();
        using var fallback = new HttpRequestMessage(HttpMethod.Get,
            "https://xccs.xboxlive.com/lists/devices?queryCurrentDevice=false&includeStorageDevices=true");
        fallback.Headers.TryAddWithoutValidation("Authorization", $"XBL3.0 x={hash};{profile.GetProperty("Token").GetString()}");
        fallback.Headers.Add("x-xbl-contract-version", "4");
        fallback.Headers.Add("skillplatform", "RemoteManagement");
        fallback.Headers.AcceptLanguage.ParseAdd("en-US");
        return ParseConsoles((await JsonAsync(fallback, cancellation)).GetProperty("result"), "id", "name");
    }

    public async Task<string> TransferAsync(CancellationToken cancellation)
    {
        var token = await FreshAsync(cancellation);
        var json = await FormAsync("https://login.live.com/oauth20_token.srf", cancellation,
            ("client_id", ClientId), ("grant_type", "refresh_token"), ("refresh_token", token.Refresh),
            ("scope", "service::http://Passport.NET/purpose::PURPOSE_XBOX_CLOUD_CONSOLE_TRANSFER_TOKEN"));
        return json.GetProperty("access_token").GetString()!;
    }

    private async Task<UserToken> FreshAsync(CancellationToken cancellation)
    {
        var token = user ?? throw new InvalidOperationException("Vincula tu cuenta Microsoft.");
        if (token.Expiry > DateTimeOffset.UtcNow.AddMinutes(1))
            return token;
        var json = await FormAsync(OAuth + "token", cancellation, ("client_id", ClientId),
            ("grant_type", "refresh_token"), ("refresh_token", token.Refresh), ("scope", Scope));
        if (ReadString(json, "error") == "invalid_grant")
        {
            Unlink();
            throw new InvalidOperationException("Vuelve a vincular tu cuenta Microsoft.");
        }
        return await SaveAsync(json, cancellation);
    }

    private async Task<UserToken> SaveAsync(JsonElement json, CancellationToken cancellation)
    {
        var token = new UserToken(json.GetProperty("access_token").GetString()!,
            ReadString(json, "refresh_token") ?? user?.Refresh ?? throw new InvalidDataException(),
            DateTimeOffset.UtcNow.AddSeconds(json.GetProperty("expires_in").GetInt32()));
        Directory.CreateDirectory(DataDirectory);
        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(token), null,
            DataProtectionScope.CurrentUser);
        string staging = TokenPath + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(staging, encrypted, cancellation);
            cancellation.ThrowIfCancellationRequested();
            File.Move(staging, TokenPath, true);
            return user = token;
        }
        finally { File.Delete(staging); }
    }

    private async Task<JsonElement> XstsAsync(string party, CancellationToken cancellation)
    {
        var token = await FreshAsync(cancellation);
        var xbox = await XboxPostAsync("https://user.auth.xboxlive.com/user/authenticate", new
        {
            Properties = new { AuthMethod = "RPS", RpsTicket = "d=" + token.Access, SiteName = "user.auth.xboxlive.com" },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT"
        }, cancellation);
        return await XboxPostAsync("https://xsts.auth.xboxlive.com/xsts/authorize", new
        {
            Properties = new { SandboxId = "RETAIL", UserTokens = new[] { xbox.GetProperty("Token").GetString() } },
            RelyingParty = party,
            TokenType = "JWT"
        }, cancellation);
    }

    private static async Task<JsonElement> XboxPostAsync(string url, object body, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body, options: new JsonSerializerOptions())
        };
        request.Headers.Add("x-xbl-contract-version", "1");
        request.Headers.Add("Origin", "https://www.xbox.com");
        request.Headers.Referrer = new Uri("https://www.xbox.com/");
        request.Headers.Add("ms-cv", "0");
        return await JsonAsync(request, cancellation);
    }

    private static async Task<JsonElement> FormAsync(string url, CancellationToken cancellation,
        params (string Key, string Value)[] values)
    {
        using var form = new FormUrlEncodedContent(values.Select(value =>
            new KeyValuePair<string, string>(value.Key, value.Value)));
        using var response = await Http.PostAsync(url, form, cancellation);
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.BadRequest)
            response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
    }

    internal static async Task<JsonElement> JsonAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        using var response = await Http.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
    }

    private static XboxConsole[] ParseConsoles(JsonElement list, string id, string name) =>
        list.EnumerateArray().Where(item => ReadString(item, id) is not null)
            .Select(item => new XboxConsole(ReadString(item, id)!, ReadString(item, name) ?? "Xbox",
                ReadString(item, "consoleType") ?? "Xbox", ReadString(item, "powerState") ?? "—")).ToArray();

    internal static string? ReadString(JsonElement json, string key) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
