namespace LocalCloud.Desktop.Features.Checks;

public static class ForgeChecks
{
    private sealed class FakeRunner(Func<string, IReadOnlyList<string>, CommandResult>? reply = null) : IForgeRunner
    {
        public readonly List<string> Calls = [];
        public CommandResult Run(string program, IReadOnlyList<string> args, string? workingDirectory = null)
        {
            Calls.Add(program + " " + string.Join(' ', args));
            return reply?.Invoke(program, args) ?? new(0, "", "");
        }
    }

    private const string Status = "{\"hosts\":{\"github.com\":[{\"state\":\"success\",\"active\":true,\"host\":\"github.com\",\"login\":\"alpha\",\"tokenSource\":\"keyring\",\"scopes\":\"gist, repo, workflow\",\"gitProtocol\":\"https\"},{\"state\":\"success\",\"active\":false,\"host\":\"github.com\",\"login\":\"beta\",\"tokenSource\":\"keyring\",\"scopes\":\"gist\",\"gitProtocol\":\"https\"},{\"state\":\"error\",\"active\":false,\"host\":\"github.com\",\"login\":\"gamma\",\"scopes\":\"repo\"}]}}";

    public static void Run(Checker c)
    {
        var accounts = ForgePlan.ParseAccounts(Status);
        c.Check("forge: several signed-in accounts are listed, the failed one is not", accounts.Count == 2 && accounts[0].Login == "alpha" && accounts[0].Active && !accounts[1].Active);
        c.Check("forge: the account list carries no token", !Status.Contains("gho_") && accounts.All(a => !a.ToString()!.Contains("gho_")));
        c.Check("forge: bad JSON gives no accounts", ForgePlan.ParseAccounts("nonsense").Count == 0);
        c.Check("forge: organisations are read as names only", ForgePlan.ParseOrgs("Org-One\n\nbad name!\norg2\n").SequenceEqual(["Org-One", "org2"]));

        var folder = Path.Combine(c.Scratch, "publish"); Directory.CreateDirectory(folder);
        PublishRequest R(string name = "my-repo", bool pub = false, PublishRoute route = PublishRoute.CreateNew, string account = "alpha", string? up = null) => new(folder, account, account, name, pub, route, up);
        c.Check("forge: a good request has no problem", ForgePlan.Problem(R(), accounts) is null);
        c.Check("forge: bad folder, name, account, missing scope and bad upstream are each named", ForgePlan.Problem(R() with { Folder = Path.Combine(c.Scratch, "missing") }, accounts) == "forge.err.folder" && ForgePlan.Problem(R("bad name"), accounts) == "forge.err.name" && ForgePlan.Problem(R(account: "nobody"), accounts) == "forge.err.account" && ForgePlan.Problem(R(account: "beta"), accounts) == "forge.err.scope" && ForgePlan.Problem(R(route: PublishRoute.Fork, up: "nonsense"), accounts) == "forge.err.upstream" && ForgePlan.Problem(R(route: PublishRoute.Fork, up: "a/b"), accounts) is null);

        var create = ForgePlan.Steps(R(), false).Select(ForgePlan.Describe).ToList();
        c.Check("forge: a new folder is initialised, recorded, then created private and sent", create.SequenceEqual(["git init", "git add --all", "git commit --message \"Initial revision\"", "gh repo create alpha/my-repo --private --source . --remote origin --push", "git ls-remote --heads origin"]));
        c.Check("forge: an existing repository folder is not re-initialised", !ForgePlan.Steps(R(), true).Any(s => s.Args.Contains("init")));
        c.Check("forge: private is the default and public must be asked for", ForgePlan.Steps(R(), true).Any(s => s.Args.Contains("--private")) && ForgePlan.Steps(R(pub: true), true).Any(s => s.Args.Contains("--public")) && !ForgePlan.Steps(R(), true).Any(s => s.Args.Contains("--public")));
        c.Check("forge: linking adds a remote and pushes the current branch", ForgePlan.Steps(R(route: PublishRoute.LinkExisting), true).Select(ForgePlan.Describe).Contains("git push --set-upstream origin HEAD") && ForgePlan.Steps(R(route: PublishRoute.LinkExisting), true).Any(s => s.Args.Contains("remote")));
        c.Check("forge: a copy of another repository uses gh fork", ForgePlan.Steps(R(route: PublishRoute.Fork, up: "up/stream"), true).Any(s => s.Program == "gh" && s.Args.Contains("fork") && s.Args.Contains("up/stream")));
        c.Check("forge: the copy-and-send route is named for what it is", ForgePlan.RouteName(PublishRoute.CopyAndPush) == "copy-and-push" && ForgePlan.RouteName(PublishRoute.Fork) == "fork");
        c.Check("forge: no command carries a token", ForgePlan.Steps(R(pub: true), false).All(s => !s.Args.Any(a => a.Contains("token", StringComparison.OrdinalIgnoreCase) || a.StartsWith("gho_"))));

        File.WriteAllText(Path.Combine(folder, ".env"), "KEY=1"); File.WriteAllText(Path.Combine(folder, "server.pem"), "x"); File.WriteAllText(Path.Combine(folder, "readme.txt"), "ok");
        var secrets = ForgePlan.SecretFiles(folder);
        c.Check("forge: files that look like credentials are found", secrets.Contains(".env") && secrets.Contains("server.pem") && !secrets.Contains("readme.txt"));
        var req = R("my-repo", true);
        c.Check("forge: confirmation needs the typed name, the public acknowledgement and the credentials acknowledgement", !ForgePlan.Confirmed(req, "wrong", true, [], false) && !ForgePlan.Confirmed(req, "my-repo", false, [], false) && !ForgePlan.Confirmed(req, "my-repo", true, secrets, false) && ForgePlan.Confirmed(req, "my-repo", true, secrets, true) && ForgePlan.Confirmed(R(), "my-repo", false, [], false));

        // Publishing with another account switches and always switches back.
        var runner = new FakeRunner();
        var ok = ForgePublisher.Publish(runner, R(account: "alpha") with { Owner = "alpha" }, accounts);
        c.Check("forge: publishing as the active account makes no switch and reports the route", ok.Ok && ok.Route == "create" && !runner.Calls.Any(x => x.Contains("auth switch")) && runner.Calls.Any(x => x.StartsWith("gh repo create")));
        var other = ForgePlan.ParseAccounts(Status.Replace("\"scopes\":\"gist\"", "\"scopes\":\"gist, repo\""));
        runner = new FakeRunner();
        ForgePublisher.Publish(runner, R(account: "beta") with { Owner = "beta" }, other);
        c.Check("forge: another account is switched to for the work and the previous one is put back", runner.Calls.First().Contains("auth switch") && runner.Calls.First().Contains("--user beta") && runner.Calls.Last().Contains("--user alpha"));
        runner = new FakeRunner((p, a) => p == "gh" && a.Contains("create") ? new CommandResult(1, "", "name already exists") : new CommandResult(0, "", ""));
        var failed = ForgePublisher.Publish(runner, R(account: "beta") with { Owner = "beta" }, other);
        c.Check("forge: a failing step stops the run, names it, and the account is still restored", !failed.Ok && failed.FailedStep!.Contains("Create the repository") && runner.Calls.Last().Contains("--user alpha") && !runner.Calls.Any(x => x.Contains("ls-remote")));
        runner = new FakeRunner((p, a) => a.Contains("switch") ? new CommandResult(1, "", "no") : new CommandResult(0, "", ""));
        c.Check("forge: if the account cannot be switched nothing is created", !ForgePublisher.Publish(runner, R(account: "beta") with { Owner = "beta" }, other).Ok && !runner.Calls.Any(x => x.Contains("repo create")));
    }
}
