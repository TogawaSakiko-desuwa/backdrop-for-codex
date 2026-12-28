namespace BackdropForCodex.App.Services.Switching;

/// <summary>Local rules reference saved profiles by ID only. They carry no media or launch consent.</summary>
internal sealed class SwitchingStore(string path)
    : LocalDocumentStore<SwitchingRules>(path, 256 * 1024, rules => rules.Validate());
