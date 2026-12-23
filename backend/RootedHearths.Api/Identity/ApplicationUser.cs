using Microsoft.AspNetCore.Identity;

namespace RootedHearths.Api.Identity;

public class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;

    // Existing accounts default to active. Invitation enrollment explicitly sets this.
    public bool IsRegistrationPending { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
        = DateTimeOffset.UtcNow;
}