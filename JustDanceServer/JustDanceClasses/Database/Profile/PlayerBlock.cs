namespace JustDanceServer.JustDanceClasses.Database.Profile;

public sealed class PlayerBlock
{
    public Guid ProfileId { get; set; }
    public Guid BlockedProfileId { get; set; }
    public DateTime CreatedAt { get; set; }
}
