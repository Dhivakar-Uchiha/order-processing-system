using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OrderProcessing.Accounts;
using OrderProcessing.Audit;
using OrderProcessing.Platform;

namespace OrderProcessing.Start;

/// <summary>The one table of the roles: what each one may do, and whether it sees the records of everybody.</summary>
public static class Roles
{
    private sealed record Role(bool SeesAllRecords, IReadOnlySet<string> Permissions);

    private static readonly Dictionary<string, Role> Table = new()
    {
        [Account.AdminRole] = new Role(SeesAllRecords: true, new HashSet<string>
        {
            Permissions.ProductsRead, Permissions.ProductsManage, Permissions.OrdersRead, Permissions.OrdersMove,
        }),
        [Account.CustomerRole] = new Role(SeesAllRecords: false, new HashSet<string>
        {
            Permissions.ProductsRead, Permissions.OrdersPlace, Permissions.OrdersRead, Permissions.OrdersCancel,
        }),
    };

    public static IReadOnlyCollection<string> Names => Table.Keys;

    public static bool Has(string? role, string permission) =>
        role is not null && Table.TryGetValue(role, out var found) && found.Permissions.Contains(permission);

    public static bool SeesAllRecords(string role) => Table.TryGetValue(role, out var found) && found.SeesAllRecords;
}

/// <summary>Access is allowed if the stored role has the permission.</summary>
public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

public sealed class PermissionHandler(IHttpContextAccessor accessor) : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        var request = accessor.HttpContext?.RequestServices.GetRequiredService<RequestInfo>();
        var isAllowed = requirement.Permission == Permissions.SignedIn
            ? request?.AccountId is not null
            : Roles.Has(request?.Role, requirement.Permission);
        if (isAllowed)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>Writes the answers 401 and 403 in the form of this application, and the audit entry of a refused access.</summary>
public sealed class AccessRefusedHandler(TimeProvider clock) : IAuthorizationMiddlewareResultHandler
{
    public async Task HandleAsync(
        RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Succeeded)
        {
            await next(context);
            return;
        }

        var request = context.RequestServices.GetRequiredService<RequestInfo>();
        if (request.AccountId is not { } accountId)
        {
            await Answers.WriteRefusalAsync(context, Refusal.NotSignedIn);
            return;
        }

        await context.RequestServices.GetRequiredService<AuditWriter>().WriteRefusalAsync(new AuditEntry
        {
            At = clock.NowUtc(),
            Kind = AuditKinds.AccessRefused,
            Actor = AuditActors.Account,
            ReferenceNumber = request.ReferenceNumber,
            AccountId = accountId,
            OrderId = IdOf(context, "/api/orders/"),
            ProductId = IdOf(context, "/api/products/"),
        });
        await Answers.WriteRefusalAsync(context, Refusal.NotAllowed);
    }

    /// <summary>The order or the product that the caller named, if the address holds the ID of one. Like the routes, it ignores capital letters.</summary>
    private static Guid? IdOf(HttpContext context, string addressStart) =>
        context.Request.Path.StartsWithSegments(addressStart.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
        && Guid.TryParseExact(context.Request.RouteValues["id"] as string, "D", out var id)
            ? id
            : null;
}

public static class Access
{
    public static void AddAccess(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, AccessRefusedHandler>();

        var authorization = services.AddAuthorizationBuilder()
            // A function without a rule is closed for everybody and not open.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAssertion(_ => false).Build());
        foreach (var permission in Permissions.All.Append(Permissions.SignedIn))
        {
            authorization.AddPolicy(permission, policy => policy.AddRequirements(new PermissionRequirement(permission)));
        }

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddSingleton<IConfigureOptions<JwtBearerOptions>, TokenChecks>();
    }

    /// <summary>All checks of a token. The key is read at each check, because the setup sets it after the services are built.</summary>
    private sealed class TokenChecks(SigningKey signingKey, TimeProvider clock) : IConfigureNamedOptions<JwtBearerOptions>
    {
        public void Configure(string? name, JwtBearerOptions options)
        {
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = SessionGate.Issuer,
                ValidateAudience = true,
                ValidAudience = SessionGate.Audience,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKeyResolver = (_, _, _, _) => [new SymmetricSecurityKey(signingKey.Value)],
                RequireExpirationTime = true,
                ValidateLifetime = true,
                LifetimeValidator = (_, expires, _, _) => expires > clock.GetUtcNow().UtcDateTime,
            };
        }

        public void Configure(JwtBearerOptions options) => Configure(JwtBearerDefaults.AuthenticationScheme, options);
    }
}
