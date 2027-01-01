using System.Net;
using OrderProcessing.Platform;

namespace OrderProcessing.Accounts;

/// <summary>Sign-up and sign-in: the only two functions without a token.</summary>
public static class AccountEndpoints
{
    private sealed record Credentials(string? UserName, string? Password);

    public static void MapAccounts(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/accounts", async (HttpRequest http, SignInLimiter limiter, SignUp signUp, CancellationToken ct) =>
        {
            // Counted before the body is read, because refused requests count too (SEC-014).
            if (limiter.TrySignUp(SourceOf(http)) is { } wait)
            {
                return Answers.Refused(Refusal.TooManyRequests(wait));
            }

            var body = await RequestReader.ReadBodyAsync<Credentials>(http, ct);
            return body.Refusal is not null
                ? Answers.Refused(body.Refusal)
                : Answers.From(await signUp.RunAsync(body.Value.UserName, body.Value.Password, ct), StatusCodes.Status201Created);
        }).AllowAnonymous().Describe(new FunctionDescription("Sign up as a customer", typeof(AccountView))
        {
            Body = typeof(Credentials),
            Statuses = [StatusCodes.Status201Created],
            Refusals = [Refusal.InvalidInput(), Refusal.UserNameTaken, Refusal.TooManyRequests(TimeSpan.Zero)],
        });

        app.MapPost("/api/sessions", async (HttpRequest http, SignIn signIn, CancellationToken ct) =>
        {
            var body = await RequestReader.ReadBodyAsync<Credentials>(http, ct);
            return body.Refusal is not null
                ? Answers.Refused(body.Refusal)
                : Answers.From(await signIn.RunAsync(body.Value.UserName, body.Value.Password, SourceOf(http)));
        }).AllowAnonymous().Describe(new FunctionDescription("Sign in and get an access token", typeof(SessionView))
        {
            Body = typeof(Credentials),
            Refusals = [Refusal.InvalidInput(), Refusal.SignInFailed, Refusal.TooManyRequests(TimeSpan.Zero)],
        });
    }

    /// <summary>The address of the connection. A header that names another one is ignored, because a caller can invent it.</summary>
    private static string SourceOf(HttpRequest http)
    {
        var address = http.HttpContext.Connection.RemoteIpAddress ?? IPAddress.None;
        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }
}
