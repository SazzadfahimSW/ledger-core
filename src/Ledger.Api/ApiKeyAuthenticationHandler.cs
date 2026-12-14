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

        var record = await _keys.FindActiveAsync(
            conn, ApiKey.Hash(presented), Context.RequestAborted);

        if (record is null)
        {
            Logger.LogWarning("Rejected an unknown or revoked api key");
            return AuthenticateResult.Fail("api key is not valid");
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, record.Name),
            new(ApiKey.WorkspaceSlugClaim, record.WorkspaceSlug),
            new(ApiKey.WorkspaceIdClaim, record.WorkspaceId.ToString())
        };

        claims.AddRange(record.Scopes.Select(s => new Claim(ApiKey.ScopeClaim, s)));

        var identity = new ClaimsIdentity(claims, SchemeName);

        return AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}