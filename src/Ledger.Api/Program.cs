using DbUp;
using Ledger.Api;
using Ledger.Api.Auth;
using Ledger.Api.Data;
using Ledger.Api.Endpoints;
using Ledger.Api.Services;
using Ledger.Api.Workspaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;
using Serilog;
using Serilog.Context;
using Serilog.Events;
using System.Text.Json.Serialization;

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
builder.Services.AddSingleton<UserRepository>();
builder.Services.AddSingleton<IdempotencyReplay>();
builder.Services.AddSingleton<LedgerService>();
builder.Services.AddSingleton<LedgerQueries>();
builder.Services.AddSingleton<TransferService>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<LedgerExceptionHandler>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
builder.Services.AddSingleton<WorkspaceRepository>();
builder.Services.AddSingleton<WorkspaceRepository>();
builder.Services.AddSingleton<WorkspaceAccessResolver>();
builder.Services.AddSingleton<DashboardRepository>();
builder.Services.AddSingleton<DemoService>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddFixedWindowLimiter("auth", limiter =>
    {
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.PermitLimit = 10;
        limiter.QueueLimit = 0;
    });
});

builder.Services
    .AddAuthentication("Smart")
    .AddPolicyScheme("Smart", "Smart", options =>
    {
        options.ForwardDefaultSelector = context =>
            context.Request.Headers.ContainsKey(ApiKey.Header)
                ? ApiKeyAuthenticationHandler.SchemeName
                : SessionAuthenticationHandler.SchemeName;
    })
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
        ApiKeyAuthenticationHandler.SchemeName, null)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(
        SessionAuthenticationHandler.SchemeName, null);

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Scopes.Read, p => p.RequireClaim(ApiKey.ScopeClaim, Scopes.Read))
    .AddPolicy(Scopes.Write, p => p.RequireClaim(ApiKey.ScopeClaim, Scopes.Write))
    .AddPolicy(Scopes.Demo, p => p.RequireClaim(ApiKey.ScopeClaim, Scopes.Demo));

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseSerilogRequestLogging();

app.Use(async (context, next) =>
{
    using (LogContext.PushProperty("TraceId", context.TraceIdentifier))
        await next();
});

app.UseRateLimiter();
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
        conn, "bootstrap", ApiKey.Hash(bootstrapKey), Scopes.Full,
        WellKnownWorkspaces.Demo, CancellationToken.None);

    Log.Information("Bootstrap api key is registered");
}

app.MapHealthChecks("/health");
app.MapAuth();
app.MapWorkspaces();
app.MapLedger(transferStrategy);
app.MapDashboard();
app.MapFallbackToFile("index.html");

app.Run();

Log.CloseAndFlush();
