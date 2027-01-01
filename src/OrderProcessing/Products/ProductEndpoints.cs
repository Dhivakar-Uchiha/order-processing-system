using OrderProcessing.Platform;

namespace OrderProcessing.Products;

public static class ProductEndpoints
{
    private sealed record NewProductBody(string? Name, decimal? Price);

    private sealed record PriceBody(decimal? Price);

    public static void MapProducts(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/products", async (
            HttpRequest http, RequestReader reader, ProductCatalog catalog, RequestInfo request, CancellationToken ct) =>
        {
            var errors = new List<FieldError>();
            var page = reader.ReadPage(http, errors);
            return errors.Count > 0
                ? Answers.Refused(Refusal.InvalidInput(errors))
                : Answers.Json(await catalog.ListAsync(withInactive: request.SeesAllRecords, page, ct));
        }).RequireAuthorization(Permissions.ProductsRead).Describe(
            new FunctionDescription("List the products. Customers see the active ones, the Admin sees all", typeof(PageView<ProductView>))
            {
                Parameters = ["page", "pageSize"],
                Refusals = [Refusal.InvalidInput()],
            });

        app.MapPost("/api/products", async (HttpRequest http, ProductCatalog catalog, CancellationToken ct) =>
        {
            var body = await RequestReader.ReadBodyAsync<NewProductBody>(http, ct);
            if (body.Refusal is not null)
            {
                return Answers.Refused(body.Refusal);
            }

            var errors = new List<FieldError>();
            CheckName(body.Value.Name, errors);
            CheckPrice(body.Value.Price, errors);
            return errors.Count > 0
                ? Answers.Refused(Refusal.InvalidInput(errors))
                : Answers.From(
                    await catalog.CreateAsync(body.Value.Name!, body.Value.Price!.Value, ct), StatusCodes.Status201Created);
        }).RequireAuthorization(Permissions.ProductsManage).Describe(new FunctionDescription("Create a product", typeof(ProductView))
        {
            Body = typeof(NewProductBody),
            Statuses = [StatusCodes.Status201Created],
            Refusals = [Refusal.InvalidInput()],
        });

        app.MapPut("/api/products/{id}/price", async (string id, HttpRequest http, ProductCatalog catalog, CancellationToken ct) =>
        {
            var productId = RequestReader.ReadId(id);
            if (productId.Refusal is not null)
            {
                return Answers.Refused(productId.Refusal);
            }

            var body = await RequestReader.ReadBodyAsync<PriceBody>(http, ct);
            if (body.Refusal is not null)
            {
                return Answers.Refused(body.Refusal);
            }

            var errors = new List<FieldError>();
            CheckPrice(body.Value.Price, errors);
            return errors.Count > 0
                ? Answers.Refused(Refusal.InvalidInput(errors))
                : Answers.From(await catalog.ChangePriceAsync(productId.Value, body.Value.Price!.Value, ct));
        }).RequireAuthorization(Permissions.ProductsManage).Describe(
            new FunctionDescription("Change the price of a product. Saved orders keep their price", typeof(ProductView))
            {
                Body = typeof(PriceBody),
                Refusals = [Refusal.InvalidInput(), Refusal.NotFound],
            });

        app.MapPost("/api/products/{id}/deactivate", (string id, ProductCatalog catalog, CancellationToken ct) =>
            SetActiveAsync(id, isActive: false, catalog, ct)).RequireAuthorization(Permissions.ProductsManage).Describe(
            new FunctionDescription("Deactivate a product, so that it can no longer be ordered", typeof(ProductView)) { Refusals = [Refusal.NotFound] });

        app.MapPost("/api/products/{id}/reactivate", (string id, ProductCatalog catalog, CancellationToken ct) =>
            SetActiveAsync(id, isActive: true, catalog, ct)).RequireAuthorization(Permissions.ProductsManage).Describe(
            new FunctionDescription("Reactivate a product", typeof(ProductView)) { Refusals = [Refusal.NotFound] });
    }

    private static async Task<IResult> SetActiveAsync(string id, bool isActive, ProductCatalog catalog, CancellationToken ct)
    {
        var productId = RequestReader.ReadId(id);
        return productId.Refusal is not null
            ? Answers.Refused(productId.Refusal)
            : Answers.From(await catalog.SetActiveAsync(productId.Value, isActive, ct));
    }

    private static void CheckName(string? name, List<FieldError> errors)
    {
        if (name is null)
        {
            errors.Add(new FieldError("name", "is missing"));
        }
        else if (!Product.IsNameAllowed(name))
        {
            errors.Add(new FieldError("name", Product.NameRule));
        }
    }

    private static void CheckPrice(decimal? price, List<FieldError> errors)
    {
        if (price is null)
        {
            errors.Add(new FieldError("price", "is missing"));
        }
        else if (!Prices.IsAllowed(price.Value))
        {
            errors.Add(new FieldError("price", Prices.Rule));
        }
    }
}
