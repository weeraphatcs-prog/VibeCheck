using System.Security.Claims;

namespace KahootClone.Auth;

public static class UserExtensions
{
    public static Guid? GetUserId(this ClaimsPrincipal? user)
    {
        var raw = user?.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(raw, out var id) ? id : null;
    }
}
