using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Guard;

/// <summary>Plugs the Guard into the shell: starts the runtime, adds a status item and a palette command.</summary>
[Feature("guard", Order = 1)]
public sealed class GuardFeature : IFeature, ICommandSource, IShellContributor
{
    private FeatureContext? _ctx;

    public IReadOnlyDictionary<string, Str> Strings => GuardStrings.All;

    public void Init(FeatureContext context)
    {
        _ctx = context;
        GuardRuntime.Start(context);
    }

    public IEnumerable<FeatureCommand> Commands() =>
        [new("guard.open", Loc.T("guard.cmd.open"), Loc.T("guard.help"), 0xe32a, () => _ctx?.Open("guard"))];

    public IEnumerable<ShellItem> StatusItems()
    {
        if (GuardRuntime.Current is not { } g) return [];
        var on = g.Enabled && g.GuardRunning;
        return [new ShellItem("guard", Loc.T(on ? "guard.on" : "guard.off"), 0xe32a, Loc.T("guard.help"), () => _ctx?.Open("guard"))];
    }
}
