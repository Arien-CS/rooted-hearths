namespace RootedHearths.Api.Households;

// Durable record of successful membership removals. Contact details and
// credentials are deliberately excluded.
public sealed class HouseholdMemberRemovalEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Guid ActorUserId { get; set; }
    public Guid TargetUserId { get; set; }
    public HouseholdRole PreviousRole { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
}
