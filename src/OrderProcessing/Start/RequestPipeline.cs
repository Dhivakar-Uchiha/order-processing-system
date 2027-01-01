using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Connections;
using Microsoft.IdentityModel.JsonWebTokens;
using OrderProcessing.Accounts;
using OrderProcessing.Audit;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;
using OrderProcessing.Platform.Logging;

namespace OrderProcessing.Start;

/// <summary>The steps of every request, in the order of the design (SOFTWARE_DESIGN.md, "Login and access").</summary>
public static class RequestPipeline
{
    public static void UseRequestPipeline(this WebApplication app)
    {
        app.UseMiddleware<ReferenceAndFailures>();
        app.UseRouting();
        app.UseAuthentication();
        app.UseMiddleware<SessionAndRequestLimit>();
        app.UseAuthorization();
        app.UseMiddleware<WholeBody>();
    }

    private static bool IsAnonymous(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null;

    /// <summary>Step 1: the reference number, the one place that catches every failure, and the entry in the system log.</summary>
    private sealed class ReferenceAndFailures(RequestDelegate next, TimeProvider clock, ILogger<ReferenceAndFailures> logger)
    {
        private const int CallerIsGone = 499;

        public async Task InvokeAsync(HttpContext context, RequestInfo request)
        {
            using var scope = logger.BeginReference(request.ReferenceNumber);
            var began = clock.GetTimestamp();
            SetCommonHeaders(context, request);

            Exception? failure = null;
            var callerIsGone = false;
            try
            {
                await next(context);
            }
            catch (Exception caught) when (IsCallerGone(context, caught))
            {
                callerIsGone = true;
                // The status of an answer that has started cannot change any more. The entry in the log still shows what happened.
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = CallerIsGone;
                }
            }
            catch (Exception caught)
            {
                failure = caught;
                await AnswerFailureAsync(context, request, caught);
            }

            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
            var duration = clock.GetElapsedTime(began).TotalMilliseconds;
            var method = KnownMethod(context.Request.Method);
            if (failure is null)
            {
                logger.RequestFinished(method, route, callerIsGone ? CallerIsGone : context.Response.StatusCode, duration, request.AccountId);
            }
            else
            {
                logger.RequestFailed(failure, method, route, context.Response.StatusCode, duration, request.AccountId);
            }
        }

        /// <summary>
        /// A reset connection is known by its type, which only the web server uses, because the request may be marked as aborted
        /// a moment later. Every other failure of reading or writing, for example of the database, stays a failure.
        /// </summary>
        private static bool IsCallerGone(HttpContext context, Exception failure) =>
            failure is ConnectionResetException
            || (failure is OperationCanceledException && context.RequestAborted.IsCancellationRequested);

        private static async Task AnswerFailureAsync(HttpContext context, RequestInfo request, Exception failure)
        {
            if (context.Response.HasStarted)
            {
                // A half answer cannot be taken back. Breaking the connection shows the caller that it is not complete.
                context.Abort();
                return;
            }

            context.Response.Clear();
            SetCommonHeaders(context, request);
            await Answers.WriteRefusalAsync(context, DatabaseFailures.ToRefusal(failure));
        }

        private static void SetCommonHeaders(HttpContext context, RequestInfo request)
        {
            context.Response.Headers[Answers.ReferenceNumberHeader] = request.ReferenceNumber;
            context.Response.Headers.CacheControl = "no-store";
        }

        /// <summary>A caller can invent a method, so only the usual ones get into the log.</summary>
        private static string KnownMethod(string method) =>
            method is "GET" or "POST" or "PUT" or "DELETE" or "PATCH" or "HEAD" or "OPTIONS" ? method : "other";
    }

    /// <summary>
    /// Steps 3 and 4: a place in the minute of the account, then the session. Only a request with an open session
    /// counts. Both steps never stop in the middle, so nobody avoids the count by breaking the connection.
    /// </summary>
    private sealed class SessionAndRequestLimit(
        RequestDelegate next, RequestLimiter limiter, SessionGate sessions, TimeProvider clock)
    {
        public async Task InvokeAsync(HttpContext context, RequestInfo request, AuditWriter audit)
        {
            if (IsAnonymous(context))
            {
                await next(context);
                return;
            }

            if (ReadToken(context) is not var (accountId, sessionNumber))
            {
                await Answers.WriteRefusalAsync(context, Refusal.NotSignedIn);
                return;
            }

            var entry = limiter.TryEnter(accountId);
            if (entry.Place is null)
            {
                if (entry.IsFirstRefusalOfMinute)
                {
                    await audit.WriteRefusalAsync(new AuditEntry
                    {
                        At = clock.NowUtc(),
                        Kind = AuditKinds.RequestLimitReached,
                        Actor = AuditActors.Account,
                        ReferenceNumber = request.ReferenceNumber,
                        AccountId = accountId,
                    });
                }

                await Answers.WriteRefusalAsync(context, Refusal.TooManyRequests(entry.Wait));
                return;
            }

            if (await EnterSessionAsync(entry.Place, accountId, sessionNumber) is not { } role)
            {
                await Answers.WriteRefusalAsync(context, Refusal.NotSignedIn);
                return;
            }

            request.SignIn(accountId, role, Roles.SeesAllRecords(role));
            await next(context);
        }

        private async Task<string?> EnterSessionAsync(RequestLimiter.Place place, Guid accountId, string sessionNumber)
        {
            string? role = null;
            try
            {
                role = await sessions.EnterAsync(accountId, sessionNumber, CancellationToken.None);
                return role;
            }
            finally
            {
                // Also after a failure of the check: then nobody knows whether the session is open, so nothing counts.
                if (role is null)
                {
                    limiter.GiveBack(place);
                }
                else
                {
                    limiter.Confirm(place);
                }
            }
        }

        private static (Guid AccountId, string SessionNumber)? ReadToken(HttpContext context) =>
            context.User.Identity?.IsAuthenticated == true
            && Guid.TryParseExact(context.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, "D", out var accountId)
            && context.User.FindFirst(SessionGate.SessionNumberClaim)?.Value is { } sessionNumber
                ? (accountId, sessionNumber)
                : null;
    }

    /// <summary>
    /// Step 6: the body of every request is read before the function does anything, also if the function needs none,
    /// because the web server applies its limit only while somebody reads. Sign-up and sign-in read it themselves.
    /// </summary>
    private sealed class WholeBody(RequestDelegate next)
    {
        public async Task InvokeAsync(HttpContext context)
        {
            if (!IsAnonymous(context)
                && (await RequestReader.ReadWholeBodyAsync(context.Request, context.RequestAborted)).Refusal is { } refusal)
            {
                await Answers.WriteRefusalAsync(context, refusal);
                return;
            }

            await next(context);
        }
    }
}
