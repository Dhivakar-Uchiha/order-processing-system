using OrderProcessing.Platform;

namespace OrderProcessing.Orders;

public static class OrderEndpoints
{
    private sealed record StatusBody(string? Status);

    public static void MapOrders(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/orders", async (
            HttpRequest http, CreateOrder createOrder, AppSettings settings, RequestInfo request, CancellationToken ct) =>
        {
            var body = await RequestReader.ReadBodyAsync<NewOrder.Body>(http, ct);
            if (body.Refusal is not null)
            {
                return Answers.Refused(body.Refusal);
            }

            var errors = new List<FieldError>();
            var requestKey = NewOrder.ReadRequestKey(http.Headers[NewOrder.RequestKeyHeader], errors);
            var lines = NewOrder.ReadLines(body.Value, settings, errors);
            if (errors.Count > 0)
            {
                return Answers.Refused(Refusal.InvalidInput(errors));
            }

            var result = await createOrder.RunAsync(request.SignedInAccountId, lines, requestKey, ct);
            if (result.Refusal is not null)
            {
                return Answers.Refused(result.Refusal);
            }

            var (order, isNew) = result.Value;
            if (!isNew)
            {
                return Answers.Json(order);
            }

            http.HttpContext.Response.Headers.Location = $"/api/orders/{order.Id}";
            return Answers.Json(order, StatusCodes.Status201Created);
        }).RequireAuthorization(Permissions.OrdersPlace).Describe(
            new FunctionDescription("Place an order. 200 instead of 201: this request key was used before, and the answer is its first order", typeof(OrderView))
            {
                Body = typeof(NewOrder.Body),
                Statuses = [StatusCodes.Status201Created, StatusCodes.Status200OK],
                HasLocation = true,
                Parameters = [NewOrder.RequestKeyHeader],
                Refusals =
                [
                    Refusal.InvalidInput(), Refusal.UnknownProduct([]), Refusal.PriceChanged([]), Refusal.ProductNotActive([]),
                    Refusal.RequestKeyReused,
                ],
            });

        app.MapGet("/api/orders/{id}", async (string id, OrderQueries queries, RequestInfo request, CancellationToken ct) =>
        {
            var orderId = RequestReader.ReadId(id);
            return orderId.Refusal is not null
                ? Answers.Refused(orderId.Refusal)
                : Answers.From(await queries.GetAsync(orderId.Value, request.OwnerFilter, ct));
        }).RequireAuthorization(Permissions.OrdersRead).Describe(
            new FunctionDescription("Read an order with its lines. A customer reads only own orders", typeof(OrderView)) { Refusals = [Refusal.NotFound] });

        app.MapGet("/api/orders", async (
            HttpRequest http, RequestReader reader, OrderQueries queries, RequestInfo request, CancellationToken ct) =>
        {
            var errors = new List<FieldError>();
            var page = reader.ReadPage(http, errors, "status");
            var statusName = RequestReader.ReadQueryValue(http, "status", errors);
            var status = OrderStatus.FromName(statusName);
            if (statusName is not null && status is null)
            {
                errors.Add(new FieldError("status", $"one of {string.Join(", ", OrderStatuses.AllNames)}"));
            }

            return errors.Count > 0
                ? Answers.Refused(Refusal.InvalidInput(errors))
                : Answers.Json(await queries.ListAsync(request.OwnerFilter, status, page, ct));
        }).RequireAuthorization(Permissions.OrdersRead).Describe(
            new FunctionDescription("List orders, the newest first. A customer sees only own orders", typeof(PageView<OrderSummary>))
            {
                Parameters = ["status", "page", "pageSize"],
                Refusals = [Refusal.InvalidInput()],
            });

        app.MapPost("/api/orders/{id}/cancel", async (
            string id, CancelOrder cancelOrder, RequestInfo request, CancellationToken ct) =>
        {
            var orderId = RequestReader.ReadId(id);
            return orderId.Refusal is not null
                ? Answers.Refused(orderId.Refusal)
                : Answers.From(await cancelOrder.RunAsync(request.SignedInAccountId, orderId.Value, ct));
        }).RequireAuthorization(Permissions.OrdersCancel).Describe(
            new FunctionDescription("Cancel an own order while it is PENDING", typeof(OrderView))
            {
                Refusals = [Refusal.NotFound, Refusal.WrongStatus(OrderStatuses.NameOf(OrderStatus.Processing))],
            });

        app.MapPut("/api/orders/{id}/status", async (
            string id, HttpRequest http, ChangeStatus changeStatus, RequestInfo request, CancellationToken ct) =>
        {
            var orderId = RequestReader.ReadId(id);
            if (orderId.Refusal is not null)
            {
                return Answers.Refused(orderId.Refusal);
            }

            var body = await RequestReader.ReadBodyAsync<StatusBody>(http, ct);
            if (body.Refusal is not null)
            {
                return Answers.Refused(body.Refusal);
            }

            return OrderStatus.FromName(body.Value.Status) is { } target
                ? Answers.From(await changeStatus.RunAsync(request.SignedInAccountId, orderId.Value, target, ct))
                : Answers.Refused(Refusal.InvalidInput(new FieldError("status", ChangeStatus.AllowedTargets)));
        }).RequireAuthorization(Permissions.OrdersMove).Describe(
            new FunctionDescription("Ship an order that is PROCESSING, or deliver one that is SHIPPED", typeof(OrderView))
            {
                Body = typeof(StatusBody),
                Refusals =
                [
                    Refusal.InvalidInput(), Refusal.NotFound, Refusal.WrongStatus(OrderStatuses.NameOf(OrderStatus.Pending)),
                ],
            });
    }
}
