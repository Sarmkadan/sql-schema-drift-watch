namespace SqlSchemaDriftWatch.Cli;

/// <summary>
/// Minimal <c>command --option value</c> parser for the schema-drift commands.
/// </summary>
public sealed class CliArguments
{
    private static readonly HashSet<string> _known = new(StringComparer.Ordinal)
    {
        "assembly", "startup-assembly", "context", "connection", "ignore", "format", "output",
        "fail-on", "save-catalog", "name", "output-dir", "namespace",
    };

    private readonly Dictionary<string, string> _options;

    private CliArguments(string command, Dictionary<string, string> options)
    {
        Command = command;
        _options = options;
    }

    public string Command { get; }

    public static CliArguments Parse(IReadOnlyList<string> args)
    {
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

            var name = token[2..];
            string value;
            var eq = name.IndexOf('=', StringComparison.Ordinal);
            if (eq >= 0)
            {
                value = name[(eq + 1)..];
                name = name[..eq];
            }
            else
            {
                if (i + 1 >= args.Count)
                {
                    throw new FormatException($"Option --{name} needs a value.");
                }

                value = args[++i];
            }

            if (!_known.Contains(name))
            {
                throw new FormatException($"Unknown option --{name}.");
            }

            options[name] = value;
        }

        return new CliArguments(command, options);
    }

    public string? Get(string name) => _options.TryGetValue(name, out var value) ? value : null;

    public string Require(string name) => Get(name) ?? throw new FormatException($"Option --{name} is required for '{Command}'.");
}
