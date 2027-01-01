using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace OrderProcessing.Tests.Unit;

/// <summary>
/// Technical check of D-001: reads the source files and finds every use of a module, a table or a type that the design does
/// not allow. The compiler cannot do this, because all modules are in one project.
/// </summary>
public sealed partial class ModuleRulesTests
{
    /// <summary>ARCHITECTURE.md, section 4, column "May depend on". Program.cs belongs to Start.</summary>
    private static readonly Dictionary<string, string[]> MayUse = new()
    {
        ["Orders"] = ["Products", "Audit", "Platform"],
        ["Products"] = ["Audit", "Platform"],
        ["Accounts"] = ["Audit", "Platform"],
        ["Audit"] = ["Platform"],
        ["Platform"] = [],
        ["Start"] = ["Orders", "Products", "Accounts", "Audit", "Platform"],
    };

    private static readonly Dictionary<string, string[]> Tables = new()
    {
        ["Orders"] = ["orders", "order_lines", "job_state"],
        ["Products"] = ["products"],
        ["Accounts"] = ["accounts", "sessions"],
        ["Audit"] = ["audit_entries"],
        ["Start"] = ["system_state"],
    };

    /// <summary>What another module may use of Products: the catalog with its results, and the endpoints for the start.</summary>
    private static readonly string[] RecordsOfModules = ["Product", "ProductTable"];

    [Fact]
    public void Every_module_uses_only_what_the_design_allows()
    {
        var sources = ReadSources();
        Assert.True(sources.Count > 30, $"Only {sources.Count} source files were found.");
        Assert.Equal(MayUse.Keys.Order(), sources.Select(source => ModuleOf(source.Path)).Distinct().Order());
        Assert.Empty(sources.SelectMany(source => Violations(source.Path, source.Text)));
    }

    [Theory]
    [InlineData("Orders/Forbidden.cs", "using OrderProcessing.Accounts;")]
    [InlineData("Orders/Forbidden.cs", "var x = db.Set<Product>();")]
    [InlineData("Orders/Forbidden.cs", "db.Database.SqlQuery<int>($\"SELECT count(*) FROM products\");")]
    [InlineData("Orders/Forbidden.cs", "db.Database.ExecuteSqlAsync($\"UPDATE accounts SET role = 'x'\");")]
    [InlineData("Accounts/Forbidden.cs", "using OrderProcessing.Orders.Job;")]
    [InlineData("Platform/Forbidden.cs", "using OrderProcessing.Audit;")]
    [InlineData("Products/Forbidden.cs", "using OrderProcessing.Start;")]
    [InlineData("Audit/Forbidden.cs", "OrderProcessing.Products.ProductCatalog? catalog = null;")]
    [InlineData("Start/Forbidden.cs", "db.Database.ExecuteSqlAsync($\"DELETE FROM sessions\");")]
    public void A_forbidden_use_is_found(string path, string line) => Assert.NotEmpty(Violations(path, line));

    private static IEnumerable<string> Violations(string path, string text)
    {
        var module = ModuleOf(path);

        // The mapping classes of Orders name types of other modules, only to declare the foreign keys.
        var isMapping = path == "Orders/OrderTables.cs";
        if (!isMapping)
        {
            foreach (Match use in Namespace().Matches(text))
            {
                var used = use.Groups[1].Value;
                if (used != module && MayUse.ContainsKey(used) && !MayUse[module].Contains(used))
                {
                    yield return $"{path} uses the module {used}";
                }
            }

            if (module is not "Products")
            {
                foreach (var name in RecordsOfModules.Where(name => Regex.IsMatch(text, $@"<{name}>|\bnew {name}\b|\b{name}\.")))
                {
                    yield return $"{path} uses {name} and not the catalog";
                }
            }
        }

        foreach (var (owner, tables) in Tables.Where(pair => pair.Key != module))
        {
            foreach (var table in tables.Where(table => Regex.IsMatch(text, $@"\b(FROM|JOIN|INTO|UPDATE|TABLE|USING)\s+{table}\b")))
            {
                yield return $"{path} uses the table {table} of {owner}";
            }
        }
    }

    private static string ModuleOf(string path) => path.Contains('/') ? path[..path.IndexOf('/')] : "Start";

    private static List<(string Path, string Text)> ReadSources([CallerFilePath] string thisFile = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "src", "OrderProcessing"));
        return
        [
            .. Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
                .Select(file => (Path: Path.GetRelativePath(root, file).Replace('\\', '/'), File: file))
                .Where(source => !source.Path.StartsWith("bin/", StringComparison.Ordinal) && !source.Path.StartsWith("obj/", StringComparison.Ordinal)
                    // Generated, and it names every table on purpose.
                    && !source.Path.StartsWith("Platform/Database/Migrations/", StringComparison.Ordinal))
                .Select(source => (source.Path, File.ReadAllText(source.File))),
        ];
    }

    [GeneratedRegex(@"\bOrderProcessing\.(\w+)")]
    private static partial Regex Namespace();
}
