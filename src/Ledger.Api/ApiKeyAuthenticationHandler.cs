using System.Security.Claims;
using System.Text.Encodings.Web;
using Ledger.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Ledger.Api;

public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "ApiKey";

    private readonly LedgerDb _db;
    private readonly ApiKeyRepository _keys;

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        LedgerDb db,
        ApiKeyRepository keys)
        : base(options, logger, encoder)
    {
        _db = db;
        _keys = keys;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(ApiKey.Header, out var values))
            return AuthenticateResult.NoResult();

        var presented = values.ToString();

        if (string.IsNullOrWhiteSpace(presented))
            return AuthenticateResult.Fail("api key is empty");

        await using var conn = await _db.OpenAsync(Context.RequestAborted);

        var name = await _keys.FindActiveNameAsync(
            conn, ApiKey.Hash(presented), Context.RequestAborted);

        if (name is null)
        {
            Logger.LogWarning("Rejected an unknown or revoked api key");
            return AuthenticateResult.Fail("api key is not valid");
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], SchemeName);

        return AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}