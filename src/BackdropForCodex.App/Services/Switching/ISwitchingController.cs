namespace BackdropForCodex.App.Services.Switching;

internal sealed record SwitchingProfile(Guid ProfileId, string Name)
{
    internal Guid? MediaId { get; init; }
}

internal interface ISwitchingController
{
    SwitchingRules Rules { get; }

    IReadOnlyList<SwitchingProfile> Profiles { get; }

    bool NeedsReset { get; }

    Guid StartingProfile(SwitchingRules rules);

    void Save(SwitchingRules rules);

    void Reset();
}
