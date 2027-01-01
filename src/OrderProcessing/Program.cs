using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using OrderProcessing.Accounts;
using OrderProcessing.Audit;
using OrderProcessing.Orders;
using OrderProcessing.Orders.Job;
using OrderProcessing.Platform;
using OrderProcessing.Platform.Database;
using OrderProcessing.Platform.Logging;
using OrderProcessing.Products;
using OrderProcessing.Start;
using Serilog;

const int StartFailed = 1;

var builder = WebApplication.CreateBuilder(args);
var (settings, problems) = AppSettings.Read(builder.Configuration);
if (settings is null)
{
    Console.Error.WriteLine("The application does not start, because these settings are wrong:");
    foreach (var problem in problems)
    {
        Console.Error.WriteLine($"- {problem}");
    }

    return StartFailed;
}

// Declared before the application, so it is closed after it and holds its last entries too.
await using var systemLog = SystemLogging.Create(settings);
builder.Services.AddSerilog(systemLog);
builder.Services.Configure<KestrelServerOptions>(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = RequestReader.MaxBodyBytes;
});

// A run of the job may finish its open batch when the application stops. It is told at the same moment as the web server;
// one after the other, a request that is still open could use up the time of the job.
builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(20);
    options.ServicesStopConcurrently = true;
});

// Platform
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SigningKey>();
builder.Services.AddSingleton<ConnectionStrings>();
builder.Services.AddSingleton<TransactionRunner>();
builder.Services.AddSingleton<RequestReader>();
builder.Services.AddScoped<RequestInfo>();
builder.Services.AddDbContextFactory<AppDbContext>((services, options) =>
    options.UseNpgsql(services.GetRequiredService<ConnectionStrings>().ForRequests));

// Audit
builder.Services.AddSingleton<AuditWriter>();

// Accounts
builder.Services.AddSingleton<PasswordHasher>();
builder.Services.AddSingleton<SignInLimiter>();
builder.Services.AddSingleton<RequestLimiter>();
builder.Services.AddSingleton<SessionGate>();
builder.Services.AddSingleton<FirstAdmin>();
builder.Services.AddScoped<SignUp>();
builder.Services.AddScoped<SignIn>();

// Products
builder.Services.AddScoped<ProductCatalog>();

// Orders
builder.Services.AddScoped<OrderQueries>();
builder.Services.AddScoped<CreateOrder>();
builder.Services.AddScoped<CancelOrder>();
builder.Services.AddScoped<ChangeStatus>();
builder.Services.AddSingleton<PendingOrdersJob>();
builder.Services.AddHostedService<JobTimer>();

// Start
builder.Services.AddScoped<SystemSetup>();
builder.Services.AddAccess();
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddInterfaceDescription(settings);
}

await using var app = builder.Build();
if (app.Environment.IsDevelopment())
{
    app.UseInterfaceDescription();
}

app.UseRequestPipeline();
app.MapAccounts();
app.MapProducts();
app.MapOrders();

// Every other address and method. The pattern also takes addresses with a dot.
app.Map("{*path}", () => Answers.Refused(Refusal.NotFound)).RequireAuthorization(Permissions.SignedIn);

try
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<SystemSetup>().RunAsync(CancellationToken.None);
}
catch (Exception failure)
{
    Console.Error.WriteLine($"The application does not start: {StartFailures.Describe(failure)}");
    return StartFailed;
}

await app.RunAsync();
return 0;
