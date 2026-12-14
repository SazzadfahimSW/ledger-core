using System.Security.Claims;
using System.Text.Encodings.Web;
using Ledger.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Ledger.Api.Auth;

public sealed class SessionAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "Session";

    private readonly LedgerDb _db;
    private readonly UserRepository _users;

    public SessionAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        LedgerDb db,
        UserRepository users)
        : base(options, logger, encoder)
    {
        _db = db;
        _users = users;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Cookies.TryGetValue(SessionToken.CookieName, out var token)
            || string.IsNullOrWhiteSpace(token))
        {
            return AuthenticateResult.NoResult();
        }

        await using var conn = await _db.OpenAsync(Context.RequestAborted);

        var session = await _users.FindActiveSessionAsync(
            conn, SessionToken.Hash(token), Context.RequestAborted);

        if (session is null)
            return AuthenticateResult.Fail("session is not valid");

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, session.UserId.ToString()),
            new(ClaimTypes.Name, session.Email),
            new(ApiKey.ScopeClaim, Scopes.Read),
            new(ApiKey.ScopeClaim, Scopes.Write)
        };

        return AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName));
    }
}