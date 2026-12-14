using System.Text.RegularExpressions;
using Ledger.Api.Auth;
using Ledger.Api.Data;
using Microsoft.Extensions.Logging;

namespace Ledger.Api.Services;

public sealed partial class AuthService
{
    private const int MinimumPasswordLength = 10;

    private static readonly string DummyHash = PasswordHash.Create("dummy-password-for-timing");

    private readonly LedgerDb _db;
    private readonly UserRepository _users;
    private readonly ILogger<AuthService> _logger;

    public AuthService(LedgerDb db, UserRepository users, ILogger<AuthService> logger)
    {
        _db = db;
        _users = users;
        _logger = logger;
    }

    public async Task<SignupResult> SignupAsync(string email, string password, CancellationToken ct = default)
    {
        email = (email ?? string.Empty).Trim().ToLowerInvariant();

        if (!EmailPattern().IsMatch(email))
            return new SignupResult(SignupStatus.InvalidEmail, Guid.Empty, null, null);

        if (password is null || password.Length < MinimumPasswordLength)
            return new SignupResult(SignupStatus.WeakPassword, Guid.Empty, null, null);

        var userId = Guid.NewGuid();

        await using var conn = await _db.OpenAsync(ct);

        var inserted = await _users.InsertUserAsync(
            conn, userId, email, PasswordHash.Create(password), ct);

        if (!inserted)
            return new SignupResult(SignupStatus.EmailTaken, Guid.Empty, null, null);

        var token = await IssueSessionAsync(conn, userId, ct);

        _logger.LogInformation("Registered user {UserId}", userId);

        return new SignupResult(SignupStatus.Created, userId, email, token);
    }

    public async Task<LoginResult> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        email = (email ?? string.Empty).Trim().ToLowerInvariant();

        await using var conn = await _db.OpenAsync(ct);

        var user = await _users.FindByEmailAsync(conn, email, ct);

        if (user is null)
        {
            PasswordHash.Verify(password ?? string.Empty, DummyHash);
            return new LoginResult(LoginStatus.Invalid, Guid.Empty, null, null);
        }

        if (!PasswordHash.Verify(password ?? string.Empty, user.PasswordHash))
        {
            _logger.LogWarning("Failed login for user {UserId}", user.Id);
            return new LoginResult(LoginStatus.Invalid, Guid.Empty, null, null);
        }

        var token = await IssueSessionAsync(conn, user.Id, ct);

        return new LoginResult(LoginStatus.Ok, user.Id, user.Email, token);
    }

    public async Task LogoutAsync(string token, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await _users.RevokeSessionAsync(conn, SessionToken.Hash(token), ct);
    }

    private async Task<string> IssueSessionAsync(
        Npgsql.NpgsqlConnection conn, Guid userId, CancellationToken ct)
    {
        var token = SessionToken.Generate();

        await _users.InsertSessionAsync(
            conn, userId, SessionToken.Hash(token),
            DateTimeOffset.UtcNow.Add(SessionToken.Lifetime), ct);

        return token;
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s.]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();
}