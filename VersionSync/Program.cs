using System.Text;
using Shared;
using VersionSync;

const int ExitOk = 0;
const int ExitFailed = 1;

try
{
    var options = Options.Parse(args);
    var root = options.Root ?? RepositoryRoot.Find();

    Console.WriteLine($"VersionSync: {Constants.Version} (from Shared/Constants.cs)");

    var changed = 0;
    foreach (var site in VersionFileRewriter.Sites)
    {
        var path = Path.Combine(root, site.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            throw new VersionSyncException($"{site.What}: file not found at {path}.");
        }

        var bytes = await File.ReadAllBytesAsync(path);
        var hasBom = HasUtf8Bom(bytes);
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));

        var rewritten = site.Rewrite(text, Constants.Version);

        // A file that already carries the right number is NOT rewritten: touching it would move its
        // timestamp on every build, which re-triggers whatever depends on it and leaves a diff that
        // says nothing.
        if (rewritten == text)
        {
            if (!options.Quiet)
            {
                Console.WriteLine($"  up to date  {site.RelativePath}");
            }
            continue;
        }

        if (options.Check)
        {
            Console.WriteLine($"  OUT OF SYNC {site.RelativePath}");
            changed++;
            continue;
        }

        await File.WriteAllBytesAsync(path, Encode(rewritten, hasBom));
        Console.WriteLine($"  updated     {site.RelativePath}");
        changed++;
    }

    if (options.Check && changed > 0)
    {
        await Console.Error.WriteLineAsync($"VersionSync: {changed} file(s) out of sync with Shared/Constants.cs. Run: dotnet run --project VersionSync");
        return ExitFailed;
    }

    if (changed > 0)
    {
        Console.WriteLine($"VersionSync: {changed} file(s) updated. Commit them with the version bump.");
    }

    return ExitOk;
}
catch (VersionSyncException ex)
{
    await Console.Error.WriteLineAsync($"VersionSync: {ex.Message}");
    return ExitFailed;
}

static bool HasUtf8Bom(byte[] bytes)
{
    return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
}

static byte[] Encode(string text, bool withBom)
{
    var body = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
    if (!withBom)
    {
        return body;
    }

    var result = new byte[body.Length + 3];
    result[0] = 0xEF;
    result[1] = 0xBB;
    result[2] = 0xBF;
    body.CopyTo(result, 3);
    return result;
}
