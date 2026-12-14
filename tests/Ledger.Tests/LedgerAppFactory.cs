using Ledger.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Ledger.Tests;

public sealed class LedgerAppFactory : WebApplicationFactory<Program>
{
    public const string TestApiKey = "lk_integration-tests";

    private static new readonly WebApplicationFactoryClientOptions ClientOptions = new()
    {
        BaseAddress = new Uri("https://localhost")
    };

    private readonly string _connectionString;

    public LedgerAppFactory(string connectionString) => _connectionString = connectionString;

    public HttpClient CreateSecureClient() => CreateClient(ClientOptions);

    public HttpClient CreateAuthenticatedClient()
    {
        var client = CreateSecureClient();
        client.DefaultRequestHeaders.Add(ApiKey.Header, TestApiKey);
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Ledger", _connectionString);
        builder.UseSetting("Ledger:BootstrapApiKey", TestApiKey);
    }
}