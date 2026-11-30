using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Kit;

/// <summary>One finding about a policy document. <see cref="Key"/> is a string key; <see cref="Args"/> fill its placeholders.</summary>
public sealed record PolicyIssue(bool IsError, string Key, string[] Args);

/// <summary>Structure checks for policy documents, with no drawing and no engine. The engine still has the final say.</summary>
public static class PolicyCheck
{
    public const int MaxLength = 10240;

    public static List<PolicyIssue> Validate(string json, PolicyKind kind = PolicyKind.Identity)
    {
        var issues = new List<PolicyIssue>();
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException e) { issues.Add(new(true, "pol.json", [e.Message])); return issues; }
        if (root is not JsonObject doc) { issues.Add(new(true, "pol.root", [])); return issues; }
        if (json.Length > MaxLength) issues.Add(new(true, "pol.size", []));
        var version = doc["Version"]?.ToString();
        if (version is not ("2012-10-17" or "2008-10-17")) issues.Add(new(false, "pol.version", []));
        var statements = doc["Statement"] switch { JsonArray a => a.ToList(), JsonObject o => [o], _ => [] };
        if (statements.Count == 0) { issues.Add(new(true, "pol.noStatement", [])); return issues; }
        var sids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < statements.Count; i++)
        {
            var n = (i + 1).ToString();
            if (statements[i] is not JsonObject s) { issues.Add(new(true, "pol.noStatement", [])); continue; }
            var effect = s["Effect"]?.ToString();
            if (effect is not ("Allow" or "Deny")) issues.Add(new(true, "pol.effect", [n]));
            if (s["Action"] is null && s["NotAction"] is null) issues.Add(new(true, "pol.action", [n]));
            var hasPrincipal = s["Principal"] is not null || s["NotPrincipal"] is not null;
            if (kind == PolicyKind.Identity)
            {
                if (s["Resource"] is null && s["NotResource"] is null) issues.Add(new(true, "pol.resource", [n]));
                if (hasPrincipal) issues.Add(new(true, "pol.principalHere", [n]));
            }
            else
            {
                if (!hasPrincipal) issues.Add(new(true, "pol.principal", [n]));
                if (kind == PolicyKind.Trust && !Mentions(s["Action"], "sts:AssumeRole") && effect == "Allow") issues.Add(new(false, "pol.trustAction", [n]));
            }
            if (s["Condition"] is not null and not JsonObject) issues.Add(new(true, "pol.condition", [n]));
            if (s["Sid"]?.ToString() is { Length: > 0 } sid && !sids.Add(sid)) issues.Add(new(true, "pol.sid", [n, sid]));
            if (kind == PolicyKind.Identity && effect == "Allow" && Mentions(s["Action"], "*") && Mentions(s["Resource"], "*")) issues.Add(new(false, "pol.wild", [n]));
        }
        return issues;
    }

    private static bool Mentions(JsonNode? node, string value) => node switch
    {
        JsonValue v => v.ToString().StartsWith(value, StringComparison.OrdinalIgnoreCase) || value == "*" && v.ToString() == "*",
        JsonArray a => a.Any(x => Mentions(x, value)),
        _ => false,
    };

    public static string Text(PolicyIssue issue) => Loc.T(issue.Key, issue.Args.Cast<object>().ToArray());
}

public enum PolicyKind { Identity, Resource, Trust }

/// <summary>A JSON policy editor: the text, a template list, and Validate and Format buttons that list the findings below it.</summary>
public sealed class PolicyEditor : StackPanel
{
    private readonly TextBox _text;
    private readonly StackPanel _findings = new();
    private readonly PolicyKind _kind;
    public string Text { get => _text.Text; set => _text.Text = value; }
    public event Action? Edited;

    public PolicyEditor(string name, string initial, PolicyKind kind, IReadOnlyList<(string Label, string Json)>? templates = null, double height = 220)
    {
        _kind = kind;
        _text = K.Code(initial, name, height);
        _text.TextChanged += (_, _) => Edited?.Invoke();
        var tools = new WrapPanel();
        if (templates is { Count: > 0 })
        {
            var drop = new Drop(templates.Select(t => (t.Json, t.Label)).ToList(), "", Loc.T("kit.template"));
            drop.Changed += json => { _text.Text = K.Pretty(json); Check(); };
            drop.Margin = new Thickness(0, 0, 8, 8);
            tools.Children.Add(drop);
        }
        var validate = Ui.Action(Loc.T("kit.validate"), () => Check(), "Outlined", 0xe86c); validate.Margin = new Thickness(0, 0, 8, 8);
        var format = Ui.Action(Loc.T("kit.format"), () => { _text.Text = K.Pretty(_text.Text); }, "Quiet", 0xe8ee); format.Margin = new Thickness(0, 0, 8, 8);
        tools.Children.Add(validate); tools.Children.Add(format);
        Children.Add(tools); Children.Add(_text); Children.Add(_findings);
        _findings.Margin = new Thickness(0, 8, 0, 0);
    }

    /// <summary>Checks the text, shows the findings and returns the number of errors.</summary>
    public int Check()
    {
        var issues = PolicyCheck.Validate(_text.Text, _kind);
        _findings.Children.Clear();
        if (issues.Count == 0) _findings.Children.Add(K.Notice("good", Loc.T("kit.valid")));
        foreach (var issue in issues)
        {
            var row = K.Notice(issue.IsError ? "bad" : "warn", (issue.IsError ? Loc.T("kit.error") : Loc.T("kit.warning")) + ": " + PolicyCheck.Text(issue));
            row.Margin = new Thickness(0, 0, 0, 6);
            _findings.Children.Add(row);
        }
        return issues.Count(i => i.IsError);
    }
}
