using Microsoft.EntityFrameworkCore;
using OrderProcessing.Audit;
using OrderProcessing.Orders;
using OrderProcessing.Orders.Job;
using OrderProcessing.Platform.Database;
using OrderProcessing.Products;
using OrderProcessing.Start;
using static OrderProcessing.Accounts.UserNames;
using Gate = OrderProcessing.Accounts.SessionGate;

namespace OrderProcessing.Tests.Unit;

/// <summary>
/// Samples for <see cref="ModuleRulesTests"/>: one way to break a border in each type. They are compiled and never run. If the
/// check does not find one of them, it has gone blind.
/// </summary>
internal static class ForbiddenUses
{
    internal sealed record FullName(OrderProcessing.Accounts.SignIn SignIn);

    // No "using" is needed for this, because the namespaces have the same parent.
    internal sealed record PartOfTheName(Accounts.SignIn SignIn);

    internal sealed record Alias(Gate Gate);

    internal static class UsingStatic
    {
        public static string Key() => KeyOf("sample.user");
    }

    internal static class InsideALambda
    {
        public static Func<Task> Work() => async () =>
        {
            await Task.Yield();
            _ = KeyOf("sample.user");
        };
    }

    internal sealed record InsideAList(IReadOnlyList<Task<Gate[]>> Gates);

    internal sealed class BaseType : List<Gate>;

    internal sealed record Audit(AuditWriter Writer);

    internal sealed record Job(PendingOrdersJob Work);

    internal sealed record Start(SystemSetup Setup);

    internal static class RecordOfProducts
    {
        public static object Read(AppDbContext db) => db.Set<Product>();
    }

    internal static class RecordOfAccounts
    {
        public static object Read(AppDbContext db) => db.Set<Accounts.Session>();
    }

    internal static class AuditTableRead
    {
        public static object Read(AppDbContext db) => db.Set<AuditEntry>();
    }

    internal static class AuditTableWritten
    {
        public static void Write(AppDbContext db, AuditEntry entry) => db.Add(entry);
    }

    internal static class Sql
    {
        public static object Read(AppDbContext db) => db.Database.SqlQuery<int>($"SELECT count(*) FROM products");
    }

    internal static class SqlInSmallLetters
    {
        public static object Read(AppDbContext db) => db.Database.SqlQuery<int>($"select count(*) from products");
    }

    internal static class SqlWithQuotesAndSchema
    {
        public static object Read(AppDbContext db) => db.Database.SqlQuery<int>($"SELECT count(*) FROM public.\"products\"");
    }

    internal static class SqlWithAListOfTables
    {
        public static object Read(AppDbContext db, Guid id) =>
            db.Database.SqlQuery<int>($"SELECT count(*) FROM orders o, products p WHERE o.id = {id}");
    }

    internal static class SqlFromConstants
    {
        private const string Table = "products";

        public static object Read(AppDbContext db) => db.Database.SqlQueryRaw<int>("SELECT count(*) FROM " + Table);
    }

    internal static class SqlUpdate
    {
        public static object Write(AppDbContext db) => db.Database.ExecuteSqlAsync($"UPDATE accounts SET role = 'x'");
    }

    internal static class SqlDelete
    {
        public static object Write(AppDbContext db) => db.Database.ExecuteSqlAsync($"DELETE FROM sessions");
    }
}

/// <summary>What Orders may do. A check that reports everything would find the samples above too.</summary>
internal static class AllowedUses
{
    public static async Task RunAsync(AppDbContext db, AuditEntry entry, Guid id)
    {
        var products = await ProductCatalog.LockForOrderAsync(db, [id], CancellationToken.None);
        AuditWriter.Add(db, entry);
        await db.Set<Order>().CountAsync();
        await db.Database.ExecuteSqlAsync($"UPDATE orders SET status = 'SHIPPED' WHERE id = {id}");
        throw new InvalidOperationException($"{products.Count} products are locked.");
    }
}
