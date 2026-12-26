namespace VersionSync;

/// <summary>Command-line options.</summary>
public sealed class Options
{
    /// <summary>Repository root; discovered by walking up from the binary when absent.</summary>
    public string? Root { get; private set; }

    /// <summary>Report out-of-sync files and exit non-zero instead of writing.</summary>
    public bool Check { get; private set; }

    /// <summary>Print only what changed.</summary>
    public bool Quiet { get; private set; }

    public static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--root":
                    if (i + 1 >= args.Length)
                    {
                        throw new VersionSyncException("--root needs a directory.");
                    }
                    options.Root = Path.GetFullPath(args[++i]);
                    break;
                case "--check":
                    options.Check = true;
                    break;
                case "--quiet":
                    options.Quiet = true;
                    break;
                default:
                    throw new VersionSyncException($"Unknown argument '{args[i]}'. Supported: --root <dir>, --check, --quiet.");
            }
        }

        return options;
    }
}
