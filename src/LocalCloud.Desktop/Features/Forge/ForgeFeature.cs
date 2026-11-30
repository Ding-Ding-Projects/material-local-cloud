using System.Diagnostics;
using System.Text.RegularExpressions;
using LocalCloud.Desktop.Pages;

namespace LocalCloud.Desktop.Features;

/// <summary>Account actions through gh. The sign-in tokens stay in gh's own credential store; this app never reads, prints or saves one.</summary>
public static class ForgeAccounts
{
    public static IForgeRunner Runner { get; set; } = new ProcessForgeRunner();

    public static IReadOnlyList<ForgeAccount> List() => Runner.Run("gh", ["auth", "status", "--json", "hosts"]) is { Ok: true } r ? ForgePlan.ParseAccounts(r.Output) : [];
    public static IReadOnlyList<string> Orgs(string account) => Runner.Run("gh", ["api", "user/orgs", "--jq", ".[].login"]) is { Ok: true } r ? ForgePlan.ParseOrgs(r.Output) : [];
    public static bool SetActive(string login) => Runner.Run("gh", ["auth", "switch", "--hostname", "github.com", "--user", login]).Ok;
    public static bool SignOut(string login) => Runner.Run("gh", ["auth", "logout", "--hostname", "github.com", "--user", login]).Ok;

    /// <summary>
    /// Starts gh's browser device sign-in and reports the one-time code and link as soon as gh prints them. The person types the code in their
    /// browser; nothing secret passes through here. Returns the process so the caller can cancel it.
    /// </summary>
    public static Process? StartDeviceLogin(Action<string> onCode, Action<bool> onDone)
    {
        try
        {
            var psi = new ProcessStartInfo("gh") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "auth", "login", "--hostname", "github.com", "--web", "--git-protocol", "https", "--skip-ssh-key", "--scopes", "repo,read:org,workflow" }) psi.ArgumentList.Add(a);
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var sent = false;
            void Line(string? data)
            {
                if (data is null) return;
                if (Regex.Match(data, @"\b[A-Z0-9]{4}-[A-Z0-9]{4}\b") is { Success: true } m) onCode(m.Value);
                if (!sent && data.Contains("Press Enter", StringComparison.OrdinalIgnoreCase)) { sent = true; try { p.StandardInput.WriteLine(); p.StandardInput.Flush(); } catch (IOException) { } }
            }
            p.OutputDataReceived += (_, e) => Line(e.Data); p.ErrorDataReceived += (_, e) => Line(e.Data);
            p.Exited += (_, _) => onDone(p.ExitCode == 0);
            p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            return p;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { onDone(false); return null; }
    }
}

[FeatureAttach(130)]
public static class ForgeFeature
{
    public static void Attach(PageContext context)
    {
        PaletteRegistry.AddSetting(context, "forge", "forge.page", "forge");
        PaletteRegistry.Add("cmd.forge", "forge.cmd", "palette.group.command", 0xe2c3, () => context.Open("forge"));
    }
}
