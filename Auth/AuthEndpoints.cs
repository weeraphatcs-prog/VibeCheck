using KahootClone.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KahootClone.Auth;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth");

        var rateLimitDisabled = string.Equals(
            Environment.GetEnvironmentVariable("RATE_LIMIT_DISABLED"), "true",
            StringComparison.OrdinalIgnoreCase);

        var register = group.MapPost("/register", async (
            [FromForm] string email,
            [FromForm] string password,
            [FromForm] string? returnUrl,
            UserManager<AppUser> userManager,
            SignInManager<AppUser> signInManager) =>
        {
            var user = new AppUser
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                AuthType = AuthType.Local,
            };

            var result = await userManager.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                var errors = string.Join(",", result.Errors.Select(e => e.Code));
                return Results.Redirect($"/register?error={Uri.EscapeDataString(errors)}");
            }

            user.LastLoginAt = DateTime.UtcNow;
            await userManager.UpdateAsync(user);
            await signInManager.SignInAsync(user, isPersistent: true);
            return Results.Redirect(SafeReturnUrl(returnUrl));
        });

        var login = group.MapPost("/login", async (
            [FromForm] string email,
            [FromForm] string password,
            [FromForm] string? returnUrl,
            UserManager<AppUser> userManager,
            SignInManager<AppUser> signInManager) =>
        {
            var result = await signInManager.PasswordSignInAsync(
                email, password, isPersistent: true, lockoutOnFailure: false);

            if (!result.Succeeded)
                return Results.Redirect("/login?error=invalid");

            var user = await userManager.FindByEmailAsync(email);
            if (user is not null)
            {
                user.LastLoginAt = DateTime.UtcNow;
                await userManager.UpdateAsync(user);
            }
            return Results.Redirect(SafeReturnUrl(returnUrl));
        });

        if (!rateLimitDisabled)
        {
            register.RequireRateLimiting("login");
            login.RequireRateLimiting("login");
        }

        group.MapPost("/logout", async (SignInManager<AppUser> signInManager) =>
        {
            await signInManager.SignOutAsync();
            return Results.Redirect("/");
        });

        group.MapPost("/external-login", (
            [FromForm] string provider,
            [FromForm] string? returnUrl,
            SignInManager<AppUser> signInManager) =>
        {
            var redirect = $"/auth/external-callback?returnUrl={Uri.EscapeDataString(SafeReturnUrl(returnUrl))}";
            var props = signInManager.ConfigureExternalAuthenticationProperties(provider, redirect);
            return Results.Challenge(props, new[] { provider });
        });

        group.MapGet("/external-callback", async (
            [FromQuery] string? returnUrl,
            [FromQuery] string? remoteError,
            UserManager<AppUser> userManager,
            SignInManager<AppUser> signInManager) =>
        {
            if (!string.IsNullOrEmpty(remoteError))
                return Results.Redirect($"/login?error={Uri.EscapeDataString("external:" + remoteError)}");

            var info = await signInManager.GetExternalLoginInfoAsync();
            if (info is null)
                return Results.Redirect("/login?error=external_no_info");

            var signInResult = await signInManager.ExternalLoginSignInAsync(
                info.LoginProvider, info.ProviderKey, isPersistent: true, bypassTwoFactor: true);

            if (signInResult.Succeeded)
            {
                var existing = await userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
                if (existing is not null)
                {
                    existing.LastLoginAt = DateTime.UtcNow;
                    await userManager.UpdateAsync(existing);
                }
                return Results.Redirect(SafeReturnUrl(returnUrl));
            }

            var email = info.Principal.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value
                ?? info.Principal.FindFirst("email")?.Value;
            if (string.IsNullOrEmpty(email))
                return Results.Redirect("/login?error=external_no_email");

            var user = await userManager.FindByEmailAsync(email);
            if (user is null)
            {
                user = new AppUser
                {
                    Id = Guid.NewGuid(),
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true,
                    AuthType = info.LoginProvider == GoogleDefaults.AuthenticationScheme
                        ? AuthType.Google
                        : AuthType.Local,
                };
                var create = await userManager.CreateAsync(user);
                if (!create.Succeeded)
                    return Results.Redirect("/login?error=external_create_failed");
            }

            var addLogin = await userManager.AddLoginAsync(user, info);
            if (!addLogin.Succeeded)
                return Results.Redirect("/login?error=external_link_failed");

            user.LastLoginAt = DateTime.UtcNow;
            await userManager.UpdateAsync(user);
            await signInManager.SignInAsync(user, isPersistent: true);
            return Results.Redirect(SafeReturnUrl(returnUrl));
        });

        return app;
    }

    private static string SafeReturnUrl(string? url)
        => !string.IsNullOrEmpty(url) && Uri.IsWellFormedUriString(url, UriKind.Relative) ? url : "/";
}
