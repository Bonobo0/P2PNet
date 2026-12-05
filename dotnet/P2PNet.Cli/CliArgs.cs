namespace P2PNet.Cli;

/// <summary>
/// 간단한 인자 파서. "--key value", "--key=value", "--flag" 형식을 지원합니다.
/// 같은 옵션을 여러 번 쓰면 모두 모읍니다(예: --meta a=1 --meta b=2).
/// </summary>
public sealed class CliArgs
{
    private readonly Dictionary<string, List<string>> _options = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Positionals { get; } = [];

    /// <summary>값을 받지 않는 옵션 이름. 여기 없는 옵션은 다음 인자를 값으로 씁니다.</summary>
    public static readonly HashSet<string> FlagNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "help", "private", "closed", "create", "force-relay", "force-direct", "verbose", "no-stay", "show-sync", "bot",
    };

    public static CliArgs Parse(IReadOnlyList<string> args)
    {
        var result = new CliArgs();
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 2)
            {
                result.Positionals.Add(arg);
                continue;
            }
            string name = arg[2..];
            string? value = null;
            int eq = name.IndexOf('=');
            if (eq >= 0)
            {
                value = name[(eq + 1)..];
                name = name[..eq];
            }
            else if (!FlagNames.Contains(name))
            {
                if (i + 1 >= args.Count) throw new CliUsageException($"--{name} needs a value");
                value = args[++i];
            }

            if (value == null) result._flags.Add(name);
            else
            {
                if (!result._options.TryGetValue(name, out var list)) result._options[name] = list = [];
                list.Add(value);
            }
        }
        return result;
    }

    public bool Flag(string name) => _flags.Contains(name);

    public string? Get(string name, string? fallback = null) =>
        _options.TryGetValue(name, out var list) && list.Count > 0 ? list[^1] : fallback;

    public IReadOnlyList<string> GetAll(string name) => _options.TryGetValue(name, out var list) ? list : [];

    public int? GetInt(string name)
    {
        string? value = Get(name);
        if (value == null) return null;
        return int.TryParse(value, out int result) ? result : throw new CliUsageException($"--{name} must be a number");
    }

    /// <summary>--meta key=value 목록을 사전으로 만듭니다.</summary>
    public Dictionary<string, string>? GetMap(string name)
    {
        var items = GetAll(name);
        if (items.Count == 0) return null;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            int eq = item.IndexOf('=');
            if (eq <= 0) throw new CliUsageException($"--{name} must be key=value");
            map[item[..eq]] = item[(eq + 1)..];
        }
        return map;
    }
}

public sealed class CliUsageException(string message) : Exception(message);
