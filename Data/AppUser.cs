using Microsoft.AspNetCore.Identity;

namespace KahootClone.Data;

public class AppUser : IdentityUser<Guid>
{
    public AuthType AuthType { get; set; } = AuthType.Local;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
}
