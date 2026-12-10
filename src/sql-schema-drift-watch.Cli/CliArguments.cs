namespace SqlSchemaDriftWatch.Cli;

/// <summary>
/// Minimal <c>command --option value</c> parser for the schema-drift commands.
/// </summary>
public sealed class CliArguments
{
    private static readonly HashSet<string> _known = new(StringComparer.Ordinal)
    {
        "assembly", "startup-assembly", "context", "connection", "ignore", "format", "output",
        "fail-on", "save-catalog", "name", "output-dir", "namespace", "on-mismatch",
    };

    private static readonly HashSet<string> _checkOnly = new(StringComparer.Ordinal)
    {
        "format", "output", "fail-on", "save-catalog",
    };

    private static readonly HashSet<string> _adoptOnly = new(StringComparer.Ordinal)
    {
        "name", "output-dir", "namespace", "on-mismatch",
    };

    private static readonly HashSet<string> _helpFlags = new(StringComparer.Ordinal) { "--help", "-h", "-?" };

    private readonly Dictionary<string, string> _options;

    private CliArguments(string command, Dictionary<string, string> options)
    {
        Command = command;
        _options = options;
    }

    public string Command { get; }

    public static CliArguments Parse(IReadOnlyList<string> args)
    {
        foreach (var token in args)
        {
            if (_helpFlags.Contains(token))
            {
                return new CliArguments("help", new Dictionary<string, string>(StringComparer.Ordinal));
            }
        }

        if (args.Count == 0 || args[0].StartsWith('-'))
        {
            throw new FormatException("Missing command. Use 'check' or 'adopt'.");
        }

        var command = args[0].ToLowerInvariant();
        if (command is not ("check" or "adopt" or "help"))
        {
            throw new FormatException($"Unknown command '{args[0]}'. Use 'check' or 'adopt'.");
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Count; i++)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                throw new FormatException($"Unexpected argument '{token}'.");
            }

            var name = OptionName(token);
            if (name.Length == 0)
            {
                throw new FormatException($"Unexpected argument '{token}'.");
            }

            if (!_known.Contains(name))
            {
                throw new FormatException($"Unknown option --{name}.");
            }

            if (command == "check" && _adoptOnly.Contains(name))
            {
                throw new FormatException($"Option --{name} is only valid for 'adopt'.");
            }

            if (command == "adopt" && _checkOnly.Contains(name))
            {
                throw new FormatException($"Option --{name} is only valid for 'check'.");
            }

            string value;
            var eq = token.IndexOf('=', StringComparison.Ordinal);
            if (eq >= 0)
            {
                value = token[(eq + 1)..];
            }
            else
            {
                if (i + 1 >= args.Count)
                {
                    throw new FormatException($"Option --{name} needs a value.");
                }

                var next = args[i + 1];
                if (next.StartsWith("--", StringComparison.Ordinal) && _known.Contains(OptionName(next)))
                {
                    throw new FormatException($"Option --{name} needs a value.");
                }

                value = args[++i];
            }

            options[name] = value;
        }

        return new CliArguments(command, options);
    }

    private static string OptionName(string token)
    {
        var body = token[2..];
        var eq = body.IndexOf('=', StringComparison.Ordinal);
        return eq >= 0 ? body[..eq] : body;
    }

    public string? Get(string name) => _options.TryGetValue(name, out var value) ? value : null;

    public string Require(string name) => Get(name) ?? throw new FormatException($"Option --{name} is required for '{Command}'.");
}
