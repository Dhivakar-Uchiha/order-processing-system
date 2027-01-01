using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using OrderProcessing.Accounts;
using OrderProcessing.Orders;
using OrderProcessing.Platform;
using OrderProcessing.Products;

namespace OrderProcessing.Start;

/// <summary>
/// The description of the interface (OpenAPI) and its page (Swagger UI), only in the environment Development (NFR-012, D-017).
/// In every other environment nothing of this is registered, so both addresses are unknown like any other.
/// </summary>
public static class InterfaceDescription
{
    public const string DocumentAddress = "/openapi/v1.json";
    public const string PageAddress = "swagger";
    private static readonly string[] Groups = ["Accounts and sessions", "Products", "Orders"];
    private const string Scheme = "Bearer";
    private const string RefusalSchema = "Refusal";
    private const string ProblemJson = "application/problem+json";
    private const string AnyId = "01a2d092-864c-7008-b8a7-4a7c4b315f50";

    public static void AddInterfaceDescription(this IServiceCollection services, AppSettings settings)
    {
        services.AddEndpointsApiExplorer();
        services.AddSingleton<IApiDescriptionProvider, BodiesAndAnswers>();
        services.ConfigureHttpJsonOptions(options =>
        {
            // Only the description uses these options. The application itself reads and writes with ApiJson.
            options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
            options.SerializerOptions.RespectNullableAnnotations = true;
        });
        services.AddOpenApi(options =>
        {
            options.ShouldInclude = function => DescriptionOf(function) is not null;
            options.CreateSchemaReferenceId = type => SchemaName(type.Type) ?? OpenApiOptions.CreateDefaultSchemaReferenceId(type);
            options.AddDocumentTransformer((document, _, _) => DescribeDocument(document));
            options.AddOperationTransformer((operation, context, _) => DescribeFunction(operation, context, settings));
            options.AddSchemaTransformer((schema, context, _) => DescribeFields(schema, context.JsonTypeInfo.Type, settings));
        });
    }

    public static void UseInterfaceDescription(this WebApplication app)
    {
        app.UseSwaggerUI(options =>
        {
            options.RoutePrefix = PageAddress;
            options.DocumentTitle = "Order Processing System, Development";
            options.SwaggerEndpoint(DocumentAddress, "Order Processing System");
        });
        app.MapOpenApi(DocumentAddress).AllowAnonymous();
    }

    private static FunctionDescription? DescriptionOf(ApiDescription function) =>
        function.ActionDescriptor.EndpointMetadata.OfType<FunctionDescription>().SingleOrDefault();

    /// <summary>OrderView becomes Order, NewOrder.Body becomes NewOrder, and a page of orders becomes OrderSummaryPage.</summary>
    private static string? SchemaName(Type type)
    {
        if (type.Namespace?.StartsWith(nameof(OrderProcessing), StringComparison.Ordinal) != true)
        {
            return null;
        }

        if (type.IsGenericType)
        {
            return $"{SchemaName(type.GetGenericArguments()[0])}Page";
        }

        var name = type.Name.Replace("View", "", StringComparison.Ordinal).Replace("Body", "", StringComparison.Ordinal);
        return type.DeclaringType == typeof(NewOrder) ? nameof(NewOrder) + name : name;
    }

    private static Task DescribeDocument(OpenApiDocument document)
    {
        document.Info = new OpenApiInfo
        {
            Title = "Order Processing System",
            Version = "v1",
            Description = "Only in the environment Development. Sign in with `POST /api/sessions`, then press **Authorize** and enter "
                + "the `accessToken`. A session ends after 5 minutes without a request, if the settings are the default ones.",
        };
        // Without this the page shows a further group without functions, named after the program.
        document.Tags = new HashSet<OpenApiTag>(Groups.Select(name => new OpenApiTag { Name = name }));
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
        {
            [Scheme] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "The `accessToken` of `POST /api/sessions`, without the word Bearer.",
            },
        };
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        document.Components.Schemas[RefusalSchema] = DescribeRefusal();
        return Task.CompletedTask;
    }

    private static OpenApiSchema DescribeRefusal()
    {
        static OpenApiSchema Text(string? description = null) => new() { Type = JsonSchemaType.String, Description = description };
        static OpenApiSchema ListOf(string description, Dictionary<string, IOpenApiSchema> fields, params string[] required) => new()
        {
            Type = JsonSchemaType.Array,
            Description = description,
            Items = new OpenApiSchema { Type = JsonSchemaType.Object, Properties = fields, Required = required.ToHashSet() },
        };

        return new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = "Problem Details (RFC 9457). Programs read `code`.",
            Required = new HashSet<string> { "type", "title", "status", "code", "referenceNumber" },
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["type"] = Text(),
                ["title"] = Text(),
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" },
                ["code"] = Text(),
                ["referenceNumber"] = Text("The same as in the header X-Reference-Number and in the system log"),
                ["errors"] = ListOf("Only with `invalid_input`", new() { ["field"] = Text(), ["rule"] = Text() }, "field", "rule"),
                ["products"] = ListOf(
                    "Only with `unknown_product`, `product_not_active` and `price_changed`. Only the last one has a price",
                    new()
                    {
                        ["productId"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
                        ["currentPrice"] = new OpenApiSchema { Type = JsonSchemaType.Number },
                        ["currency"] = Text(),
                    },
                    "productId"),
                ["currentStatus"] = Text("Only with `wrong_status`"),
            },
        };
    }

    private static Task DescribeFunction(OpenApiOperation operation, OpenApiOperationTransformerContext context, AppSettings settings)
    {
        var description = DescriptionOf(context.Description)!;
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        var permission = metadata.OfType<IAuthorizeData>().Select(rule => rule.Policy).SingleOrDefault();
        string[] roles = permission is null ? [] : [.. Roles.Names.Where(role => Roles.Has(role, permission))];
        operation.Summary = description.Summary;
        operation.Description = permission is null ? "For everybody, without a token." : $"Role: {string.Join(" or ", roles)}.";
        operation.Tags = new HashSet<OpenApiTagReference> { new(GroupOf(context.Description), context.Document) };
        if (permission is not null)
        {
            operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Scheme, context.Document)] = [] }];
        }

        foreach (var id in operation.Parameters?.OfType<OpenApiParameter>().Where(parameter => parameter.Name == "id") ?? [])
        {
            id.Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
        }

        foreach (var name in description.Parameters)
        {
            (operation.Parameters ??= []).Add(DescribeParameter(name, settings));
        }

        foreach (var answer in operation.Responses!.Values.OfType<OpenApiResponse>())
        {
            answer.Headers = Headers(withWait: false);
        }

        if (description.HasLocation && operation.Responses["201"] is OpenApiResponse { Headers: { } headers })
        {
            headers["Location"] = new OpenApiHeader
            {
                Description = "The address of the new entry",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" },
            };
        }

        foreach (var group in RefusalsOf(description, permission, roles).GroupBy(refusal => refusal.Status).OrderBy(group => group.Key))
        {
            operation.Responses[group.Key.ToString(CultureInfo.InvariantCulture)] = new OpenApiResponse
            {
                Description = string.Join(", ", group.Select(refusal => $"`{refusal.Code}`: {refusal.Message}")),
                Headers = Headers(withWait: group.Any(refusal => refusal.RetryAfter is not null)),
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    [ProblemJson] = new()
                    {
                        Schema = new OpenApiSchemaReference(RefusalSchema, context.Document),
                        Examples = group.ToDictionary(refusal => refusal.Code, IOpenApiExample (refusal) => ExampleOf(refusal)),
                    },
                },
            };
        }

        return Task.CompletedTask;
    }

    /// <summary>The refusals of the function, and those of the steps before it (<see cref="RequestPipeline"/>).</summary>
    private static IEnumerable<Refusal> RefusalsOf(FunctionDescription description, string? permission, string[] roles)
    {
        IEnumerable<Refusal> refusals = [.. description.Refusals, Refusal.RequestTooLarge, Refusal.UnexpectedFailure,
            Refusal.TryAgain, Refusal.DatabaseNotAvailable];
        if (description.Body is not null)
        {
            refusals = refusals.Append(Refusal.UnsupportedMediaType);
        }

        if (permission is not null)
        {
            refusals = refusals.Append(Refusal.NotSignedIn).Append(Refusal.TooManyRequests(TimeSpan.Zero));
            if (roles.Length < Roles.Names.Count)
            {
                refusals = refusals.Append(Refusal.NotAllowed);
            }
        }

        return refusals;
    }

    private static OpenApiExample ExampleOf(Refusal refusal)
    {
        var body = new JsonObject
        {
            ["type"] = "about:blank",
            ["title"] = refusal.Message,
            ["status"] = refusal.Status,
            ["code"] = refusal.Code,
            ["referenceNumber"] = "6f3ba4c4815349c8a452566054a40fae",
        };
        foreach (var (name, value) in refusal.Code switch
        {
            "invalid_input" => Refusal.InvalidInput(new FieldError("page", "whole number from 1")).Details,
            "price_changed" => Refusal.PriceChanged([new RefusedProduct(Guid.Parse(AnyId), 24.90m, "INR")]).Details,
            "unknown_product" or "product_not_active" => Refusal.UnknownProduct([new RefusedProduct(Guid.Parse(AnyId))]).Details,
            _ => refusal.Details,
        })
        {
            body[name] = JsonSerializer.SerializeToNode(value, ApiJson.Options);
        }

        return new OpenApiExample { Value = body };
    }

    private static Dictionary<string, IOpenApiHeader> Headers(bool withWait)
    {
        var headers = new Dictionary<string, IOpenApiHeader>
        {
            [Answers.ReferenceNumberHeader] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } },
        };
        if (withWait)
        {
            headers["Retry-After"] = new OpenApiHeader
            {
                Description = "Seconds to wait. Not with `database_not_available`",
                Schema = new OpenApiSchema { Type = JsonSchemaType.Integer },
            };
        }

        return headers;
    }

    private static string GroupOf(ApiDescription function) => function.RelativePath!.Split('/')[1] switch
    {
        "orders" => Groups[2],
        "products" => Groups[1],
        _ => Groups[0],
    };

    private static OpenApiParameter DescribeParameter(string name, AppSettings settings) => name switch
    {
        "page" => Query(name, Whole(1, null, 1), "A page after the last one is empty"),
        "pageSize" => Query(name, Whole(1, settings.MaxPageSize, settings.DefaultPageSize), null),
        "status" => Query(name, OneOf(OrderStatuses.AllNames), "Only orders with this status"),
        NewOrder.RequestKeyHeader => new OpenApiParameter
        {
            Name = name,
            In = ParameterLocation.Header,
            Description = "A new value for each new order. The same request with the same key never makes a second order",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = NewOrder.LongestRequestKey },
        },
        _ => throw new InvalidOperationException($"The parameter {name} has no description."),
    };

    private static OpenApiParameter Query(string name, OpenApiSchema schema, string? description) =>
        new() { Name = name, In = ParameterLocation.Query, Schema = schema, Description = description };

    private static OpenApiSchema Whole(int lowest, int? highest, int usual) => new()
    {
        Type = JsonSchemaType.Integer,
        Minimum = Text(lowest),
        Maximum = highest is { } limit ? Text(limit) : null,
        Default = usual,
    };

    private static OpenApiSchema OneOf(IEnumerable<string> names) =>
        new() { Type = JsonSchemaType.String, Enum = [.. names.Select(name => (JsonNode)name)] };

    /// <summary>The rules of the fields, from the same constants and settings that the checks use.</summary>
    private static Task DescribeFields(OpenApiSchema schema, Type type, AppSettings settings)
    {
        if (SchemaName(type) is not { } owner || schema.Properties is not { } fields)
        {
            return Task.CompletedTask;
        }

        // A body may leave out nothing, although it is read as if it could. An answer leaves out only what is empty.
        var isBody = type.Name.EndsWith("Body", StringComparison.Ordinal) || type.Name == "Credentials";
        schema.Required = fields.Where(field => isBody || field.Key != "customerId").Select(field => field.Key).ToHashSet();
        if (isBody)
        {
            schema.AdditionalPropertiesAllowed = false;
        }

        foreach (var (name, field) in fields)
        {
            if (field is not OpenApiSchema rule)
            {
                continue;
            }

            rule.Type &= ~JsonSchemaType.Null;
            switch ($"{owner}.{name}")
            {
                case "Credentials.userName":
                    (rule.MinLength, rule.MaxLength, rule.Pattern) = (UserNames.Shortest, UserNames.Longest, UserNames.Characters);
                    goto case "SignIn.userName";
                case "SignIn.userName":
                    rule.Examples = ["sample.user"];
                    break;
                case "Credentials.password":
                    (rule.MinLength, rule.MaxLength) = (AppSettings.PasswordMinLength, AppSettings.PasswordMaxLength);
                    goto case "SignIn.password";
                case "SignIn.password":
                    (rule.Format, rule.Examples) = ("password", ["invented-pass-1"]);
                    break;
                case "NewProduct.name":
                    (rule.MinLength, rule.MaxLength, rule.Examples) = (ProductNames.Shortest, ProductNames.Longest, ["Sample lamp"]);
                    break;
                case "NewProduct.price" or "Price.price" or "NewOrderLine.expectedPrice":
                    (rule.Minimum, rule.Maximum, rule.MultipleOf) = (Text(Prices.Lowest), Text(Prices.Highest), 0.01m);
                    rule.Examples = [24.90m];
                    break;
                case "NewOrder.lines":
                    (rule.MinItems, rule.MaxItems) = (1, settings.MaxOrderLines);
                    rule.Description = "Each product in one line only";
                    break;
                case "NewOrderLine.quantity":
                    (rule.Minimum, rule.Maximum, rule.Examples) = (Text(1), Text(settings.MaxLineQuantity), [2]);
                    break;
                case "NewOrderLine.productId":
                    rule.Examples = [AnyId];
                    break;
                case "Status.status":
                    rule.Enum = [OrderStatuses.NameOf(OrderStatus.Shipped), OrderStatuses.NameOf(OrderStatus.Delivered)];
                    break;
                case "Order.status" or "OrderSummary.status":
                    rule.Enum = [.. OrderStatuses.AllNames.Select(status => (JsonNode)status)];
                    break;
                case "Order.customerId" or "OrderSummary.customerId":
                    rule.Description = "Only for the Admin";
                    break;
                case "Session.endsAt":
                    rule.Description = "The latest end of the session. It ends earlier after `idleSeconds` without a request";
                    break;
            }
        }

        return Task.CompletedTask;
    }

    private static string Text(IFormattable number) => number.ToString(null, CultureInfo.InvariantCulture);

    /// <summary>Tells the framework the types of body and answer, which it cannot see because the functions read the request themselves.</summary>
    private sealed class BodiesAndAnswers : IApiDescriptionProvider
    {
        /// <summary>After the provider of the framework, which makes the entries.</summary>
        public int Order => 0;

        public void OnProvidersExecuting(ApiDescriptionProviderContext context)
        {
            foreach (var function in context.Results)
            {
                if (DescriptionOf(function) is not { } description)
                {
                    continue;
                }

                if (description.Body is { } body)
                {
                    function.ParameterDescriptions.Add(new ApiParameterDescription
                    {
                        Name = "body",
                        Type = body,
                        Source = BindingSource.Body,
                        IsRequired = true,
                    });
                    function.SupportedRequestFormats.Add(new ApiRequestFormat { MediaType = "application/json" });
                }

                function.SupportedResponseTypes.Clear();
                foreach (var status in description.Statuses)
                {
                    function.SupportedResponseTypes.Add(new ApiResponseType
                    {
                        Type = description.Answer,
                        StatusCode = status,
                        ApiResponseFormats = [new ApiResponseFormat { MediaType = "application/json" }],
                    });
                }
            }
        }

        public void OnProvidersExecuted(ApiDescriptionProviderContext context)
        {
        }
    }
}
