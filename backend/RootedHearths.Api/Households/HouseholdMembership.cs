using RootedHearths.Api.Identity;

namespace RootedHearths.Api.Households;

public class HouseholdMembership
{
    public Guid HouseholdId { get; set; }

    public Household Household { get; set; } = null!;

    public Guid UserId { get; set; }

    public ApplicationUser User { get; set; } = null!;

    public HouseholdRole Role { get; set; }
        = HouseholdRole.Member;

    public MembershipStatus Status { get; set; }
        = MembershipStatus.Inactive;

    public DateTimeOffset JoinedAtUtc { get; set; }
        = DateTimeOffset.UtcNow;
}