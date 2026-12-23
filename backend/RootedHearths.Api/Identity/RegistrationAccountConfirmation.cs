using Microsoft.AspNetCore.Identity;

namespace RootedHearths.Api.Identity;

/// <summary>Prevent unfinished enrollments from acquiring an Identity session.</summary>
public sealed class RegistrationAccountConfirmation : IUserConfirmation<ApplicationUser>
{
    public Task<bool> IsConfirmedAsync(
        UserManager<ApplicationUser> manager, ApplicationUser user) =>
        Task.FromResult(!user.IsRegistrationPending);
}
