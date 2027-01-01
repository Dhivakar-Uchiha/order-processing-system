using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OrderProcessing.Audit;
using OrderProcessing.Platform;

namespace OrderProcessing.Tests.Unit;

/// <summary>
/// Technical check of D-001: finds every use of a module, a table or a type that the design does not allow. The compiler
/// cannot do this, because all modules are in one project. Most is read from the compiled code, where it makes no difference
/// how a name was written. The source files show what the compiler leaves out: constants, nameof and a "using" without a use.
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
    private static readonly string[] RecordsOfProducts = ["Product", "ProductTable"];

    private static readonly Type[] TypesOfTheApplication = typeof(AppSettings).Assembly.GetTypes();

    /// <summary>The types whose rows are in a table, and their mapping classes. Only the module that owns the table uses them.</summary>
    private static readonly HashSet<Type> Records =
        [.. TypesOfTheApplication.Where(type => RecordOf(type) is not null).SelectMany(type => new[] { type, RecordOf(type)! })];

    [Fact]
    public void Every_module_uses_only_what_the_design_allows()
    {
        // Types inside another one are read together with it. The migrations are generated, and name every table on purpose.
        var types = TypesOfTheApplication
            .Where(type => !type.IsNested && type.Namespace != "OrderProcessing.Platform.Database.Migrations").ToList();
        Assert.Equal(MayUse.Keys.Order(), types.Select(ModuleOf).Distinct().Order());
        Assert.Equal(Tables.Values.Sum(tables => tables.Length), Records.Count / 2);
        Assert.Empty(types.SelectMany(type => Violations(type, ModuleOf(type))));
    }

    [Fact]
    public void Every_source_file_names_only_what_the_design_allows()
    {
        var sources = ReadSources();
        Assert.True(sources.Count > 30, $"Only {sources.Count} source files were found.");
        Assert.Equal(MayUse.Keys.Order(), sources.Select(source => ModuleOf(source.Path)).Distinct().Order());
        Assert.Empty(sources.SelectMany(source => Violations(source.Path, source.Text)));
        // The compiled code knows only the namespace. So it must be the one of the folder.
        Assert.All(sources.Where(source => source.Path.Contains('/')), source =>
            Assert.Equal([ModuleOf(source.Path)], DeclaredNamespace().Matches(source.Text).Select(match => match.Groups[1].Value)));
    }

    [Theory]
    [InlineData("Orders", typeof(ForbiddenUses.FullName))]
    [InlineData("Orders", typeof(ForbiddenUses.PartOfTheName))]
    [InlineData("Orders", typeof(ForbiddenUses.Alias))]
    [InlineData("Orders", typeof(ForbiddenUses.UsingStatic))]
    [InlineData("Orders", typeof(ForbiddenUses.InsideALambda))]
    [InlineData("Orders", typeof(ForbiddenUses.InsideAList))]
    [InlineData("Orders", typeof(ForbiddenUses.BaseType))]
    [InlineData("Platform", typeof(ForbiddenUses.Audit))]
    [InlineData("Accounts", typeof(ForbiddenUses.Job))]
    [InlineData("Products", typeof(ForbiddenUses.Start))]
    [InlineData("Orders", typeof(ForbiddenUses.RecordOfProducts))]
    [InlineData("Start", typeof(ForbiddenUses.RecordOfProducts))]
    [InlineData("Start", typeof(ForbiddenUses.RecordOfAccounts))]
    [InlineData("Orders", typeof(ForbiddenUses.AuditTableRead))]
    [InlineData("Orders", typeof(ForbiddenUses.AuditTableWritten))]
    [InlineData("Orders", typeof(ForbiddenUses.Sql))]
    [InlineData("Orders", typeof(ForbiddenUses.SqlInSmallLetters))]
    [InlineData("Orders", typeof(ForbiddenUses.SqlWithQuotesAndSchema))]
    [InlineData("Orders", typeof(ForbiddenUses.SqlWithAListOfTables))]
    [InlineData("Orders", typeof(ForbiddenUses.SqlFromConstants))]
    [InlineData("Orders", typeof(ForbiddenUses.SqlUpdate))]
    [InlineData("Start", typeof(ForbiddenUses.SqlDelete))]
    public void A_forbidden_use_in_the_compiled_code_is_found(string module, Type type) => Assert.NotEmpty(Violations(type, module));

    [Fact]
    public void An_allowed_use_is_not_reported() => Assert.Empty(Violations(typeof(AllowedUses), "Orders"));

    [Theory]
    [InlineData("Orders/Forbidden.cs", "using OrderProcessing.Accounts;")]
    [InlineData("Orders/Forbidden.cs", "using static OrderProcessing.Accounts.UserNames;")]
    [InlineData("Orders/Forbidden.cs", "using Names = OrderProcessing.Accounts.UserNames;")]
    [InlineData("Orders/Forbidden.cs", "var x = nameof(Accounts.Session);")]
    [InlineData("Orders/Forbidden.cs", "var x = db.Set<Product>();")]
    [InlineData("Orders/Forbidden.cs", "var x = nameof(Product.Price);")]
    [InlineData("Accounts/Forbidden.cs", "using OrderProcessing.Orders.Job;")]
    [InlineData("Accounts/Forbidden.cs", "var x = global::OrderProcessing.Orders.NewOrder.LongestRequestKey;")]
    [InlineData("Platform/Forbidden.cs", "using OrderProcessing.Audit;")]
    [InlineData("Products/Forbidden.cs", "using OrderProcessing.Start;")]
    [InlineData("Audit/Forbidden.cs", "OrderProcessing.Products.ProductCatalog? catalog = null;")]
    [InlineData("Forbidden.cs", "global using OrderProcessing.Accounts;")]
    public void A_forbidden_name_in_a_source_file_is_found(string path, string line) => Assert.NotEmpty(Violations(path, line));

    private static IEnumerable<string> Violations(Type type, string module)
    {
        var uses = CompiledUses.Of(type);
        foreach (var used in uses.Types)
        {
            var owner = ModuleOf(used);
            // The compiler adds types of its own, which have no namespace or a foreign one.
            if (owner == module || used.Assembly != typeof(AppSettings).Assembly
                || used.Namespace?.StartsWith("OrderProcessing.", StringComparison.Ordinal) != true)
            {
                continue;
            }

            if (Records.Contains(used))
            {
                // A mapping class names the record of another module, only to declare a foreign key. An audit entry is made by
                // everybody, and given to the AuditWriter.
                if (RecordOf(type) is null && used != typeof(AuditEntry))
                {
                    yield return $"{type} uses {used}, which is a record of {owner}";
                }
            }
            else if (!MayUse[module].Contains(owner))
            {
                yield return $"{type} uses {used} of the module {owner}";
            }
        }

        if (module != "Audit" && uses.GenericCalls.Any(call =>
            call.DeclaringType?.Namespace?.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) == true
            && call.GetGenericArguments().Contains(typeof(AuditEntry))))
        {
            yield return $"{type} uses the table of the audit entries and not the AuditWriter";
        }

        foreach (var (owner, tables) in Tables.Where(pair => pair.Key != module))
        {
            foreach (var table in tables.Where(table => uses.Texts.Any(text =>
                WordOfSql().IsMatch(text) && Regex.IsMatch(text, $@"\b{table}\b", RegexOptions.IgnoreCase))))
            {
                yield return $"{type} uses the table {table} of {owner}";
            }
        }
    }

    private static IEnumerable<string> Violations(string path, string text)
    {
        var module = ModuleOf(path);
        // The mapping classes of Orders name types of other modules, only to declare the foreign keys.
        if (path != "Orders/OrderTables.cs")
        {
            foreach (var used in NamedModule().Matches(text).Select(match => match.Groups[1].Value))
            {
                if (used != module && MayUse.ContainsKey(used) && !MayUse[module].Contains(used))
                {
                    yield return $"{path} names the module {used}";
                }
            }

            foreach (var name in RecordsOfProducts.Where(name => module != "Products" && Regex.IsMatch(text, $@"<{name}>|\bnew {name}\b|\b{name}\.")))
            {
                yield return $"{path} uses {name} and not the catalog";
            }
        }

        if (text.Contains("global using", StringComparison.Ordinal))
        {
            yield return $"{path} opens a namespace for all modules";
        }
    }

    private static string ModuleOf(string path) => path.Contains('/') ? path[..path.IndexOf('/')] : "Start";

    /// <summary>Program has no namespace and belongs to Start.</summary>
    private static string ModuleOf(Type type) =>
        type.Namespace?.Split('.') is ["OrderProcessing", var module, ..] ? module : "Start";

    /// <summary>The record of a mapping class, or null if the type is none.</summary>
    private static Type? RecordOf(Type type) => type.GetInterfaces()
        .FirstOrDefault(one => one.IsGenericType && one.GetGenericTypeDefinition() == typeof(IEntityTypeConfiguration<>))?.GetGenericArguments()[0];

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

    /// <summary>With the full name, or with the part that is enough inside the namespace OrderProcessing.</summary>
    [GeneratedRegex(@"(?:\bOrderProcessing\.|(?<![\w.]))(Orders|Products|Accounts|Audit|Platform|Start)\b(?:\.\w|;)")]
    private static partial Regex NamedModule();

    [GeneratedRegex(@"^namespace OrderProcessing\.(\w+)", RegexOptions.Multiline)]
    private static partial Regex DeclaredNamespace();

    [GeneratedRegex(@"\b(FROM|JOIN|INTO|UPDATE|TABLE|USING|TRUNCATE|COPY)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WordOfSql();
}
