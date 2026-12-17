namespace RootedHearths.Api.Households;

public class Household
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; }
        = DateTimeOffset.UtcNow;

    public ICollection<HouseholdMembership> Memberships
        { get; set; } = new List<HouseholdMembership>();
}