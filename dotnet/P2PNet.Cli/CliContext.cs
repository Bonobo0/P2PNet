namespace P2PNet.Cli;

/// <summary>공통 옵션(서버 주소, App Key, 프로필)과 로그인된 LobbyClient.</summary>
public sealed class CliContext
{
    public required string ServerUrl { get; init; }
    public required string AppKey { get; init; }
    public required string Profile { get; init; }
    public string? DisplayName { get; init; }
    public required CliArgs Args { get; init; }

    public static CliContext From(CliArgs args) => new()
    {
        ServerUrl = args.Get("server") ?? Environment.GetEnvironmentVariable("P2PNET_SERVER") ?? "http://localhost:8080",
        AppKey = args.Get("app-key") ?? Environment.GetEnvironmentVariable("P2PNET_APP_KEY") ?? "dev-app-key",
        Profile = args.Get("profile") ?? "default",
        DisplayName = args.Get("name"),
        Args = args,
    };

    /// <summary>
    /// 프로필별 기기 ID를 ~/.p2pnet-cli/&lt;profile&gt;.device 에 저장해 두고 재사용합니다.
    /// 같은 프로필은 같은 게스트 계정이 됩니다. 한 PC에서 여러 플레이어를 띄우려면 --profile을 다르게 주세요.
    /// </summary>
    public string LoadOrCreateDeviceId()
    {
        foreach (char c in Profile)
            if (!char.IsLetterOrDigit(c) && c != '-' && c != '_') throw new CliUsageException("--profile may contain only letters, digits, '-' and '_'");
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".p2pnet-cli");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, Profile + ".device");
        if (File.Exists(path))
        {
            string existing = File.ReadAllText(path).Trim();
            if (existing.Length >= 16) return existing;
        }
        string id = DeviceIdentity.NewDeviceId();
        File.WriteAllText(path, id);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return id;
    }

    public async Task<LobbyClient> LoginAsync()
    {
        var lobby = new LobbyClient(ServerUrl, new HttpClientTransport());
        var session = await lobby.LoginGuestAsync(AppKey, LoadOrCreateDeviceId(), DisplayName ?? Profile);
        Console.WriteLine($"logged in as {session.DisplayName} ({session.AccountId})");
        return lobby;
    }
}
