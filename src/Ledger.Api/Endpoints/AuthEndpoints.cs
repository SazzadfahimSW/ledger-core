using Ledger.Api.Auth;
using Ledger.Api.Services;

namespace Ledger.Api.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuth(this WebApplication app)
    {
        var auth = app.MapGroup("/auth").RequireRateLimiting("auth");

        auth.MapPost("/signup", async (
            SignupRequest req, AuthService authService, HttpContext http, CancellationToken ct) =>
        {
            var result = await authService.SignupAsync(req.Email, req.Password, ct);

            return result.Status switch
            {
                SignupStatus.Created => SetCookieAndReturn(http, result.Token!, result.UserId, result.Email!),
                SignupStatus.EmailTaken => Results.Conflict(new { error = "that email is already registered" }),
                SignupStatus.InvalidEmail => Results.BadRequest(new { error = "that email is not valid" }),
                SignupStatus.WeakPassword => Results.BadRequest(new { error = "password must be at least 10 characters" }),
                _ => Results.BadRequest()
            };
        });

        auth.MapPost("/login", async (
            LoginRequest req, AuthService authService, HttpContext http, CancellationToken ct) =>
        {
            var result = await authService.LoginAsync(req.Email, req.Password, ct);

            return result.Status == LoginStatus.Ok
                ? SetCookieAndReturn(http, result.Token!, result.UserId, result.Email!)
                : Results.Json(new { error = "email or password is incorrect" }, statusCode: 401);
        });

        auth.MapPost("/logout", async (AuthService authService, HttpContext http, CancellationToken ct) =>
        {
            if (http.Request.Cookies.TryGetValue(SessionToken.CookieName, out var token)
                && !string.IsNullOrWhiteSpace(token))
            {
                await authService.LogoutAsync(token, ct);
            }

            http.Response.Cookies.Delete(SessionToken.CookieName);
            return Results.NoContent();
        });

        auth.MapGet("/me", (HttpContext http) =>
        {
            if (http.User.Identity?.IsAuthenticated != true)
                return Results.Json(new { error = "not signed in" }, statusCode: 401);

            return Results.Ok(new
            {
                userId = http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
                email = http.User.Identity.Name
            });
        });
    }

    private static IResult SetCookieAndReturn(HttpContext http, string token, Guid userId, string email)
    {
        http.Response.Cookies.Append(SessionToken.CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = DateTimeOffset.UtcNow.Add(SessionToken.Lifetime)
        });

        return Results.Ok(new { userId, email });
    }
}