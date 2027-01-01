using Microsoft.EntityFrameworkCore;
using OrderProcessing.Audit;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Orders;

/// <summary>An Admin moves an order one step forward (FR-003). Check and change are one statement (BR-003).</summary>
public sealed class ChangeStatus(TransactionRunner transactions, OrderQueries queries, TimeProvider clock, RequestInfo request)
{
    public const string AllowedTargets = "SHIPPED or DELIVERED";

    public Task<Result<OrderView>> RunAsync(Guid accountId, Guid orderId, OrderStatus target, CancellationToken cancellationToken)
    {
        if (OrderStatus.Before(target) is not { } expected)
        {
            return Task.FromResult<Result<OrderView>>(Refusal.InvalidInput(new FieldError("status", AllowedTargets)));
        }

        return transactions.RunAsync<OrderView>(async (db, ct) =>
        {
            var changed = await TryMoveAsync(db, orderId, expected, target, ct);
            var order = await queries.FindAsync(db, orderId, owner: null, ct);
            if (order is null)
            {
                return Refusal.NotFound;
            }

            if (!changed && order.Status == expected.Name)
            {
                // The job has moved the order between the two statements. Now it has the expected status, and a refusal
                // that names this status would contradict itself.
                changed = await TryMoveAsync(db, orderId, expected, target, ct);
                order = (await queries.FindAsync(db, orderId, owner: null, ct))!;
            }

            if (!changed)
            {
                return Refusal.WrongStatus(order.Status);
            }

            AuditWriter.Add(db, StatusChange.Entry(
                orderId, expected, target, clock.NowUtc(), request.ReferenceNumber, accountId));
            await db.SaveChangesAsync(ct);
            return order;
        }, cancellationToken);
    }

    private async Task<bool> TryMoveAsync(
        AppDbContext db, Guid orderId, OrderStatus expected, OrderStatus target, CancellationToken cancellationToken)
    {
        var now = clock.NowUtc();
        return await db.Set<Order>()
            .Where(order => order.Id == orderId && order.Status == expected)
            .ExecuteUpdateAsync(order => order
                .SetProperty(o => o.Status, target)
                .SetProperty(o => o.UpdatedAt, now), cancellationToken) == 1;
    }
}

/// <summary>The audit entry of a changed status, made in one place for the customer, the Admin and the job.</summary>
internal static class StatusChange
{
    /// <param name="accountId">Null for the background job.</param>
    public static AuditEntry Entry(
        Guid orderId, OrderStatus from, OrderStatus to, DateTime at, string referenceNumber, Guid? accountId) => new()
        {
            At = at,
            Kind = AuditKinds.OrderStatusChanged,
            Actor = accountId is null ? AuditActors.Job : AuditActors.Account,
            ReferenceNumber = referenceNumber,
            AccountId = accountId,
            OrderId = orderId,
            OldStatus = from.Name,
            NewStatus = to.Name,
        };
}
