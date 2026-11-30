using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalCloud.Desktop.Features;

public sealed record ForgeAccount(string Login, string Host, bool Active, string Scopes, string TokenSource);

public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Runs git and gh. Always a program and an argument list, never a shell, so the commands can be listed and checked.</summary>
public interface IForgeRunner
{
    CommandResult Run(string program, IReadOnlyList<string> args, string? workingDirectory = null);
}

public sealed class ProcessForgeRunner : IForgeRunner
{
    public CommandResult Run(string program, IReadOnlyList<string> args, string? workingDirectory = null)
    {
        try
        {
            var psi = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            if (workingDirectory is not null) psi.WorkingDirectory = workingDirectory;
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["GH_PROMPT_DISABLED"] = "1"; psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync(); var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(120_000)) { try { p.Kill(true); } catch (InvalidOperationException) { } return new(-1, output, "timed out"); }
            return new(p.ExitCode, output, err.Result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return new(-1, "", e.Message); }
    }
}

public enum PublishRoute { CreateNew, LinkExisting, Fork, CopyAndPush }

public sealed record PublishRequest(string Folder, string Account, string Owner, string Name, bool Public, PublishRoute Route, string? UpstreamRepo = null);

public sealed record PublishStep(string Description, string Program, IReadOnlyList<string> Args, string? WorkingDirectory);

/// <summary>
/// Planning for publishing a folder as an repository on a forge, through git and gh only. A plan is a list of exact commands, shown before anything
/// runs, and the route taken is always reported. gh keeps the sign-in tokens in the operating-system credential store; nothing here reads or stores one.
/// </summary>
public static class ForgePlan
{
    private static readonly Regex NamePattern = new(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled);
    private static readonly Regex LoginPattern = new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$", RegexOptions.Compiled);

    /// <summary>File names that usually hold credentials. Publishing stops until the person says to go ahead anyway.</summary>
    public static readonly string[] SecretLooking = [".env", ".env.local", "id_rsa", "id_ed25519", "credentials.json", "secrets.json", ".npmrc", ".pypirc", "settings.json"];
    public static readonly string[] SecretExtensions = [".pem", ".pfx", ".p12", ".key", ".kdbx", ".bin"];

    public static IReadOnlyList<ForgeAccount> ParseAccounts(string json)
    {
        var list = new List<ForgeAccount>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("hosts", out var hosts)) return list;
            foreach (var host in hosts.EnumerateObject())
                foreach (var a in host.Value.EnumerateArray())
                {
                    var login = a.TryGetProperty("login", out var l) ? l.GetString() ?? "" : "";
                    if (!LoginPattern.IsMatch(login) || (a.TryGetProperty("state", out var st) && st.GetString() != "success")) continue;
                    list.Add(new(login, host.Name, a.TryGetProperty("active", out var act) && act.GetBoolean(), a.TryGetProperty("scopes", out var sc) ? sc.GetString() ?? "" : "", a.TryGetProperty("tokenSource", out var ts) ? ts.GetString() ?? "" : ""));
                }
        }
        catch (JsonException) { list.Clear(); }
        return list;
    }

    public static IReadOnlyList<string> ParseOrgs(string output) => output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(x => LoginPattern.IsMatch(x)).ToList();

    public static bool HasRepoScope(ForgeAccount a) => a.Scopes.Split(',', StringSplitOptions.TrimEntries).Contains("repo");

    /// <summary>The first reason this request cannot go ahead, or null. A key for a message, never raw text.</summary>
    public static string? Problem(PublishRequest r, IReadOnlyList<ForgeAccount> accounts)
    {
        if (!Directory.Exists(r.Folder)) return "forge.err.folder";
        if (!NamePattern.IsMatch(r.Name) || r.Name is "." or "..") return "forge.err.name";
        if (!LoginPattern.IsMatch(r.Owner)) return "forge.err.owner";
        var account = accounts.FirstOrDefault(a => a.Login == r.Account);
        if (account is null) return "forge.err.account";
        if (!HasRepoScope(account)) return "forge.err.scope";
        if (r.Route == PublishRoute.Fork && (r.UpstreamRepo is null || !Regex.IsMatch(r.UpstreamRepo, @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$"))) return "forge.err.upstream";
        return null;
    }

    /// <summary>Top-level files in the folder (outside .git) whose names suggest credentials. The person must acknowledge these before publishing.</summary>
    public static IReadOnlyList<string> SecretFiles(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "node_modules" + Path.DirectorySeparatorChar))
                .Select(f => Path.GetRelativePath(folder, f))
                .Where(f => SecretLooking.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase) || SecretExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Take(50).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The exact commands for the route. Nothing is hidden: the same list is shown in the confirmation.</summary>
    public static IReadOnlyList<PublishStep> Steps(PublishRequest r, bool folderIsRepo)
    {
        var full = r.Owner + "/" + r.Name;
        var vis = r.Public ? "--public" : "--private";
        var steps = new List<PublishStep>();
        if (r.Route != PublishRoute.Fork && !folderIsRepo)
        {
            steps.Add(new("Start version control in the folder", "git", ["init"], r.Folder));
            steps.Add(new("Record everything as the first revision", "git", ["add", "--all"], r.Folder));
            steps.Add(new("Make the first revision", "git", ["commit", "--message", "Initial revision"], r.Folder));
        }
        switch (r.Route)
        {
            case PublishRoute.CreateNew:
            case PublishRoute.CopyAndPush:
                steps.Add(new("Create the repository on the forge and send the folder", "gh", ["repo", "create", full, vis, "--source", ".", "--remote", "origin", "--push"], r.Folder));
                break;
            case PublishRoute.LinkExisting:
                steps.Add(new("Point the folder at the existing repository", "git", ["remote", "add", "origin", "https://github.com/" + full + ".git"], r.Folder));
                steps.Add(new("Send the current branch", "git", ["push", "--set-upstream", "origin", "HEAD"], r.Folder));
                break;
            case PublishRoute.Fork:
                steps.Add(new("Make your own copy of the upstream repository", "gh", ["repo", "fork", r.UpstreamRepo!, "--remote", "--remote-name", "origin"], r.Folder));
                steps.Add(new("Send the current branch to your copy", "git", ["push", "--set-upstream", "origin", "HEAD"], r.Folder));
                break;
        }
        steps.Add(new("Check that the forge has it", "git", ["ls-remote", "--heads", "origin"], r.Folder));
        return steps;
    }

    public static string Describe(PublishStep s) => s.Program + " " + string.Join(' ', s.Args.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));

    /// <summary>Public needs an extra, separate acknowledgement. Private needs the typed repository name.</summary>
    public static bool Confirmed(PublishRequest r, string typedName, bool understandsPublic, IReadOnlyList<string> secretFiles, bool acknowledgedSecrets) =>
        typedName == r.Name && (!r.Public || understandsPublic) && (secretFiles.Count == 0 || acknowledgedSecrets);

    public static string RouteName(PublishRoute r) => r switch { PublishRoute.CreateNew => "create", PublishRoute.LinkExisting => "link", PublishRoute.Fork => "fork", _ => "copy-and-push" };
}

/// <summary>Runs a plan with an account switched for the duration and puts the previously active account back, whatever happens.</summary>
public static class ForgePublisher
{
    public sealed record Outcome(bool Ok, string Route, IReadOnlyList<string> Log, string? FailedStep);

    public static Outcome Publish(IForgeRunner runner, PublishRequest r, IReadOnlyList<ForgeAccount> accounts)
    {
        var log = new List<string>();
        var previous = accounts.FirstOrDefault(a => a.Active)?.Login;
        var folderIsRepo = Directory.Exists(Path.Combine(r.Folder, ".git"));
        var route = ForgePlan.RouteName(r.Route);
        try
        {
            if (previous != r.Account && !runner.Run("gh", ["auth", "switch", "--hostname", "github.com", "--user", r.Account]).Ok) return new(false, route, log, "switch account");
            foreach (var step in ForgePlan.Steps(r, folderIsRepo))
            {
                var res = runner.Run(step.Program, step.Args, step.WorkingDirectory);
                log.Add("$ " + ForgePlan.Describe(step)); if (res.Output.Length > 0) log.Add(res.Output.Trim()); if (res.Error.Length > 0) log.Add(res.Error.Trim());
                if (!res.Ok) return new(false, route, log, step.Description);
            }
            return new(true, route, log, null);
        }
        finally
        {
            if (previous is not null && previous != r.Account) runner.Run("gh", ["auth", "switch", "--hostname", "github.com", "--user", previous]);
        }
    }
}
