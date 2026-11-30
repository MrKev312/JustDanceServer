namespace JustDanceServer.JustDanceClasses.Database.Profile;

public sealed class PlayerSocialPreferences
{
    public Guid ProfileId { get; set; }
    public bool CrossPlayEnabled { get; set; } = true;
}
