using LocalCloud.Desktop.Pages;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// The built-in authenticator. Accounts live in one file sealed for the Windows user, so issuers and names are protected as well as
/// secrets. Nothing here touches the network.
/// </summary>
[FeatureAttach(95)]
public static class AuthenticatorFeature
{
    public static AuthenticatorVault Vault { get; private set; } = new(new DpapiProtector(), Path.Combine(Path.GetTempPath(), "mlc-authenticator-unset.bin"));
    public static event Action? Changed;

    public static void Attach(PageContext context)
    {
        var test = Environment.GetCommandLineArgs().Any(a => a is "--probe" or "--shots");
        Vault = new AuthenticatorVault(new DpapiProtector(), Path.Combine(test ? context.Settings.Folder : FeaturePaths.DataDirectory, "authenticator.bin"));
        Vault.Load();
        PaletteRegistry.Add("cmd.authenticator", "auth.cmd", "palette.group.command", 0xe899, () => context.Open("authenticator"));
        PaletteRegistry.AddSetting(context, "authenticator", "auth.page", "authenticator");
    }

    public static void Raise() => Changed?.Invoke();

    /// <summary>The system clock is far enough off that codes would be refused: earlier than this build, or more than ten years ahead of it.</summary>
    public static string? ClockProblem(DateTimeOffset now, DateTimeOffset built) =>
        now < built.AddDays(-1) ? "behind" : now > built.AddYears(10) ? "ahead" : null;

    public static DateTimeOffset BuildTime()
    {
        var stamp = typeof(AuthenticatorFeature).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false).OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildTimestamp")?.Value;
        return DateTimeOffset.TryParse(stamp, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t) ? t : DateTimeOffset.MinValue;
    }

    /// <summary>The ordinary export: labels and parameters, never secrets, and it says so.</summary>
    public static string ExportWithoutSecrets(IEnumerable<OtpAccount> accounts) =>
        System.Text.Json.JsonSerializer.Serialize(new { note = "Secrets are not included in this export.", accounts = accounts.Select(a => new { a.Issuer, a.Name, a.Algorithm, a.Digits, a.Period }) }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
}
