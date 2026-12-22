using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Aelora.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Aelora.Endpoints;

public static class AuthEndpoints
{
    private static readonly PasswordHasher<string> Hasher = new();
    public static string Version(string? hash) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash ?? "")));
    public static bool HasPassword(StateStore store) => !string.IsNullOrEmpty(store.Query(s => s.PasswordHash));
    public static bool ManagedByEnvironment(IConfiguration config) => !string.IsNullOrWhiteSpace(GetPassword(config).Value);
    public static (string? Value, string? SourceKey) GetPassword(IConfiguration config) => AppConfig.GetWithSource(config, "AELORA_PASSWORD", "ARIA2FAST_PASSWORD");
    public static AuthStatus Status(StateStore store, IConfiguration config) => new(HasPassword(store), ManagedByEnvironment(config));

    public sealed record AuthStatus(bool PasswordRequired, bool ManagedByEnv);

    public sealed class AccessRequirement : IAuthorizationRequirement;
    public sealed class AccessHandler(StateStore store) : AuthorizationHandler<AccessRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AccessRequirement requirement)
        {
            if (!HasPassword(store) || context.User.Identity?.IsAuthenticated == true)
                context.Succeed(requirement);
            return Task.CompletedTask;
        }
    }

    public static void Initialize(StateStore store, IConfiguration config)
    {
        var (supplied, sourceKey) = GetPassword(config);
        if (string.IsNullOrWhiteSpace(supplied)) return;
        if (supplied.Length is < 12 or > 1024) throw new ArgumentException($"{sourceKey} 长度须为 12 至 1024 个字符");
        var old = store.Query(s => s.PasswordHash);
        if (string.IsNullOrEmpty(old) || Hasher.VerifyHashedPassword("admin", old, supplied) == PasswordVerificationResult.Failed)
            store.Update(s => s.PasswordHash = Hasher.HashPassword("admin", supplied));
    }

    public static void MapAuth(this WebApplication app)
    {
        app.MapGet("/api/auth", (HttpContext c, StateStore store) =>
        {
            var passwordRequired = HasPassword(store);
            return new { authenticated = !passwordRequired || c.User.Identity?.IsAuthenticated == true, passwordRequired };
        });
        app.MapPost("/api/auth/login", async (LoginRequest input, HttpContext c, StateStore store) =>
        {
            var hash = store.Query(s => s.PasswordHash);
            if (string.IsNullOrEmpty(hash)) return Results.Ok(new { ok = true });
            if (string.IsNullOrEmpty(input.Password) || input.Password.Length > 1024 || Hasher.VerifyHashedPassword("admin", hash, input.Password) == PasswordVerificationResult.Failed)
                return Results.Json(new { error = "密码不正确" }, statusCode: 401);
            var identity = new ClaimsIdentity([new(ClaimTypes.Name, "admin"), new("version", Version(hash))], CookieAuthenticationDefaults.AuthenticationScheme);
            await c.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
            return Results.Ok(new { ok = true });
        }).RequireRateLimiting("login");
        app.MapPost("/api/auth/logout", async (HttpContext c) => { await c.SignOutAsync(); return Results.Ok(); }).RequireAuthorization();
        app.MapPost("/api/auth/password", async (PasswordRequest input, HttpContext c, StateStore store, IConfiguration configuration) =>
        {
            if (ManagedByEnvironment(configuration)) throw new ArgumentException($"密码由 {GetPassword(configuration).SourceKey} 环境变量管理，请修改环境变量后重启");
            var hash = store.Query(s => s.PasswordHash);
            if (!string.IsNullOrEmpty(hash) && (string.IsNullOrEmpty(input.CurrentPassword) || input.CurrentPassword.Length > 1024 || Hasher.VerifyHashedPassword("admin", hash, input.CurrentPassword) == PasswordVerificationResult.Failed))
                return Results.BadRequest(new { error = "当前密码不正确" });
            if (string.IsNullOrWhiteSpace(input.NewPassword) || input.NewPassword.Length is < 12 or > 1024)
                throw new ArgumentException("新密码长度须为 12 至 1024 个字符");
            var nextHash = Hasher.HashPassword("admin", input.NewPassword);
            store.Update(s =>
            {
                if (s.PasswordHash != hash) throw new ArgumentException("密码状态已变更，请重试");
                s.PasswordHash = nextHash;
            });
            DeleteLegacyInitialPassword(store);
            await c.SignOutAsync();
            return Results.Ok(new { ok = true });
        }).RequireAuthorization().RequireRateLimiting("login");
        app.MapPost("/api/auth/password/clear", async (ClearPasswordRequest input, HttpContext c, StateStore store, IConfiguration configuration) =>
        {
            if (ManagedByEnvironment(configuration)) throw new ArgumentException($"密码由 {GetPassword(configuration).SourceKey} 环境变量管理，请移除环境变量后重启");
            var hash = store.Query(s => s.PasswordHash);
            if (string.IsNullOrEmpty(hash)) return Results.Ok(new { ok = true });
            if (string.IsNullOrEmpty(input.CurrentPassword) || input.CurrentPassword.Length > 1024 || Hasher.VerifyHashedPassword("admin", hash, input.CurrentPassword) == PasswordVerificationResult.Failed)
                return Results.BadRequest(new { error = "当前密码不正确" });
            store.Update(s =>
            {
                if (s.PasswordHash != hash) throw new ArgumentException("密码状态已变更，请重试");
                s.PasswordHash = "";
            });
            DeleteLegacyInitialPassword(store);
            await c.SignOutAsync();
            return Results.Ok(new { ok = true });
        }).RequireAuthorization().RequireRateLimiting("login");
    }

    private static void DeleteLegacyInitialPassword(StateStore store)
    {
        var path = Path.Combine(store.DataDirectory, "initial-password.txt");
        if (File.Exists(path)) File.Delete(path);
    }

    public sealed record LoginRequest(string? Password);
    public sealed record PasswordRequest(string? CurrentPassword, string? NewPassword);
    public sealed record ClearPasswordRequest(string? CurrentPassword);
}
