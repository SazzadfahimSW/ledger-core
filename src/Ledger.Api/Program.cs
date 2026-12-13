using DbUp;
using Ledger.Api;
using Ledger.Api.Data;
using Ledger.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Serilog;
using Serilog.Context;
using Serilog.Events;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate:
        "[{Timestamp:HH:mm:ss} {Level:u3}] {TraceId} {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog();

var connectionString = builder.Configuration.GetConnectionString("Ledger")
    ?? throw new InvalidOperationException("ConnectionStrings:Ledger is not configured");

var transferStrategy = builder.Configuration
    .GetValue("Ledger:TransferStrategy", TransferStrategy.RowLock);

builder.Services.AddSingleton(new LedgerDb(connectionString));
builder.Services.AddSingleton<JournalRepository>();
builder.Services.AddSingleton<QueryRepository>();
builder.Services.AddSingleton<ApiKeyRepository>();
builder.Services.AddSingleton<IdempotencyReplay>();
builder.Services.AddSingleton<LedgerService>();
builder.Services.AddSingleton<LedgerQueries>();
builder.Services.AddSingleton<TransferService>();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<LedgerExceptionHandler>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

builder.Services
    .AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
        ApiKeyAuthenticationHandler.SchemeName, null);

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(Scopes.Read, p => p.RequireClaim(ApiKey.ScopeClaim, Scopes.Read));
    options.AddPolicy(Scopes.Write, p => p.RequireClaim(ApiKey.ScopeClaim, Scopes.Write));
    options.AddPolicy(Scopes.Demo, p => p.RequireClaim(ApiKey.ScopeClaim, Scopes.Demo));
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseSerilogRequestLogging();

app.Use(async (context, next) =>
{
    using (LogContext.PushProperty("TraceId", context.TraceIdentifier))
        await next();
});

app.UseAuthentication();
app.UseAuthorization();

if (builder.Configuration.GetValue("Ledger:RunMigrationsOnStartup", app.Environment.IsDevelopment()))
{
    var migrations = Path.Combine(AppContext.BaseDirectory, "db", "migrations");

    var upgrader = DeployChanges.To
        .PostgresqlDatabase(connectionString)
        .WithScriptsFromFileSystem(migrations)
        .LogToConsole()
        .Build();

    var result = upgrader.PerformUpgrade();
    if (!result.Successful) throw result.Error;

    Log.Information("Database schema is up to date");
}

var bootstrapKey = builder.Configuration["Ledger:BootstrapApiKey"];

if (!string.IsNullOrWhiteSpace(bootstrapKey))
{
    var db = app.Services.GetRequiredService<LedgerDb>();
    var apiKeys = app.Services.GetRequiredService<ApiKeyRepository>();

    await using var conn = await db.OpenAsync();

    await apiKeys.EnsureAsync(
        conn, "bootstrap", ApiKey.Hash(bootstrapKey), Scopes.Full, CancellationToken.None);

    Log.Information("Bootstrap api key is registered");
}

app.MapGet("/", () => Results.Ok(new
{
    service = "ledger-core",
    endpoints = new[]
    {
        "GET  /health",
        "GET  /accounts",
        "POST /accounts",
        "GET  /accounts/{id}/balance",
        "GET  /accounts/{id}/entries",
        "POST /entries",
        "POST /transfers",
        "GET  /reconciliation"
    },
    note = "All endpoints except /health require an X-API-Key header."
}));

app.MapHealthChecks("/health");

var read = app.MapGroup("").RequireAuthorization(Scopes.Read);
var write = app.MapGroup("").RequireAuthorization(Scopes.Write);

write.MapPost("/accounts", async (CreateAccountRequest req, LedgerService store, CancellationToken ct) =>
{
    var id = await store.CreateAccountAsync(req.Code, req.Name, req.Kind, req.Currency, ct);
    return Results.Created($"/accounts/{id}", new { id });
});

read.MapGet("/accounts", async (
    string? cursor, int? limit, LedgerQueries queries, CancellationToken ct) =>
    Results.Ok(await queries.ListAccountsAsync(cursor, limit, ct)));

write.MapPost("/entries", async (PostEntryRequest req, LedgerService store, CancellationToken ct) =>
{
    var lines = req.Lines
        .Select(l => new NewEntryLine(l.AccountId, new Money(l.AmountMinor, l.Currency)))
        .ToList();

    var result = await store.PostEntryAsync(
        req.IdempotencyKey, req.Description, req.OccurredAt ?? DateTimeOffset.UtcNow, lines, ct);

    return result.Replayed
        ? Results.Ok(new { id = result.Id, replayed = true })
        : Results.Created($"/entries/{result.Id}", new { id = result.Id, replayed = false });
});

write.MapPost("/transfers", async (TransferRequest req, TransferService transfers, CancellationToken ct) =>
{
    var result = await transfers.TransferAsync(
        transferStrategy, req.FromAccountId, req.ToAccountId,
        new Money(req.AmountMinor, req.Currency), req.IdempotencyKey, ct);

    return result.Replayed
        ? Results.Ok(new { id = result.Id, replayed = true })
        : Results.Created($"/entries/{result.Id}", new { id = result.Id, replayed = false });
});

read.MapGet("/accounts/{id:guid}/balance", async (Guid id, LedgerService store, CancellationToken ct) =>
{
    var balance = await store.GetBalanceAsync(id, ct);

    return balance is null
        ? Results.NotFound()
        : Results.Ok(new { accountId = id, balanceMinor = balance.AmountMinor, currency = balance.Currency });
});

read.MapGet("/accounts/{id:guid}/entries", async (
    Guid id, string? cursor, int? limit, LedgerQueries queries, CancellationToken ct) =>
    Results.Ok(await queries.ListAccountEntriesAsync(id, cursor, limit, ct)));

read.MapGet("/reconciliation", async (LedgerService store, CancellationToken ct) =>
{
    var drift = await store.ReconcileAsync(ct);
    return Results.Ok(new { balanced = drift.Count == 0, drift });
});

app.Run();

Log.CloseAndFlush();

public partial class Program { }