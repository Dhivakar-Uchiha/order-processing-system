using System.Security.Cryptography;
using System.Text.RegularExpressions;
using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration.Containers;

[Collection(nameof(Containers))]
[Trait("Category", "Container")]
public sealed partial class RepositoryTests
{
    private const string Scanner = "ghcr.io/gitleaks/gitleaks:v8.30.1";

    [Fact(Timeout = Limit.Containers)]
    public async Task TC_127_No_secrets_in_the_repository()
    {
        var folder = Directory.CreateTempSubdirectory("order-processing-scan-").FullName;
        try
        {
            var clone = Path.Combine(folder, "clone");
            await GitAsync("clone", "--quiet", "--no-local", Command.Root, clone);

            var history = await ScanAsync(clone, "git");
            Assert.True(history.ExitCode == 0, history.All);
            Assert.True(CommitsIn(history) > 0, history.All);
            var files = await ScanAsync(clone, "dir");
            Assert.True(files.ExitCode == 0, files.All);

            // The other half of the proof: a key that was there for one commit only is found.
            var file = Path.Combine(clone, "invented.txt");
            await File.WriteAllTextAsync(file, $"token = {"ghp" + "_"}{RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 36)}\n");
            await CommitAsync(clone, "add");
            File.Delete(file);
            await CommitAsync(clone, "remove");

            var changed = await ScanAsync(clone, "git");
            Assert.Equal(1, changed.ExitCode);
            Assert.Contains("leaks found: 1", changed.All, StringComparison.Ordinal);
            // gitleaks does not count a commit that only removes lines.
            Assert.True(CommitsIn(changed) > CommitsIn(history), changed.All);
        }
        finally
        {
            Command.DeleteFolder(folder);
        }
    }

    private static Task<CommandResult> ScanAsync(string folder, string kind) => Command.RunAsync(
        "docker",
        ["run", "--rm", "--network", "none", "--volume", $"{folder}:/repository:ro", Scanner, kind, "/repository", "--no-banner", "--no-color", "--redact"]);

    private static int CommitsIn(CommandResult scan) =>
        int.Parse(CommitCount().Match(scan.All).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    private static async Task CommitAsync(string folder, string message)
    {
        await GitAsync("-C", folder, "add", "--all");
        await GitAsync("-C", folder, "-c", "user.name=test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false",
            "commit", "--quiet", "--message", message);
    }

    private static async Task GitAsync(params string[] arguments) => (await Command.RunAsync("git", arguments)).IsOk();

    [GeneratedRegex(@"(\d+) commits scanned")]
    private static partial Regex CommitCount();
}
