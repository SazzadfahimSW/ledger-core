namespace Ledger.Api.Auth;

public sealed record UserCredentials(Guid Id, string Email, string PasswordHash);

public sealed record SessionUser(Guid UserId, string Email);

public enum SignupStatus { Created, EmailTaken, InvalidEmail, WeakPassword }

public enum LoginStatus { Ok, Invalid }

public sealed record SignupResult(SignupStatus Status, Guid UserId, string? Email, string? Token);

public sealed record LoginResult(LoginStatus Status, Guid UserId, string? Email, string? Token);