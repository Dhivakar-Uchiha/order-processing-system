using Microsoft.EntityFrameworkCore;
using OrderProcessing.Audit;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;

namespace OrderProcessing.Orders;

/// <summary>
/// A customer cancels an own order while it is PENDING (FR-006). Check and change are one statement, so a cancellation
/// and a job run on the same order can never both succeed (BR-003).
/// </summary>
public sealed class CancelOrder(TransactionRunner transactions, OrderQueries queries, TimeProvider clock, RequestInfo request)
{
    public async Task<Result<OrderView>> RunAsync(Guid customerId, Guid orderId, CancellationToken cancellationToken)
    {
        var result = await transactions.RunAsync<OrderView>(async (db, ct) =>
        {
            var now = clock.NowUtc();
            var changed = await db.Set<Order>()
                .Where(order => order.Id == orderId && order.CustomerId == customerId && order.Status == OrderStatus.Pending)
                .ExecuteUpdateAsync(order => order
                    .SetProperty(o => o.Status, OrderStatus.Cancelled)
                    .SetProperty(o => o.UpdatedAt, now), ct);

            if (changed == 1)
            {
                AuditWriter.Add(db, StatusChange.Entry(
                    orderId, OrderStatus.Pending, OrderStatus.Cancelled, clock.NowUtc(), request.ReferenceNumber, customerId));
                await db.SaveChangesAsync(ct);
            }

            var order = await queries.FindAsync(db, orderId, customerId, ct);
            return order is null ? Refusal.NotFound : changed == 1 ? order : Refusal.WrongStatus(order.Status);
        }, cancellationToken);

        return result.Refusal == Refusal.NotFound ? await queries.RefuseUnknownAsync(orderId, cancellationToken) : result;
    }
}
