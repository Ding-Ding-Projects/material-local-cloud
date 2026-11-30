namespace LocalCloud.Features.A;

internal static class Groups
{
    public static readonly (string Name, Func<Action<string, bool>, Task> Run)[] All =
    [
        ("regex", RegexChecks.Run),
        ("base64", Base64Checks.Run),
        ("exports", ExportChecks.Run),
        ("quicktype", QuicktypeChecks.Run),
        ("colour", ColourChecks.Run),
        ("motion", MotionChecks.Run),
        ("changelog", ChangelogChecks.Run),
        ("markdown", MarkdownChecks.Run),
        ("converter", ConverterChecks.Run),
        ("editor", ExternalEditorChecks.Run),
        ("ollama", OllamaChecks.Run),
        ("updates", UpdatesChecks.Run),
        ("appearance", AppearanceChecks.Run),
        ("disks", VirtualDiskChecks.Run),
        ("drawing", DrawingChecks.Run),
        ("logo", LogoChecks.Run),
    ];
}
