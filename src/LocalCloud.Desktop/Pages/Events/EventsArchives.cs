using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Events;

public sealed partial class EventsPage
{
    private ListView<ArchiveInfo>? _archiveList;
    private ListView<ReplayInfo>? _replayList;
    private string Region2 => Region.Length == 0 ? "us-east-1" : Region;

    private string BusArn(string bus) => $"arn:aws:events:{Region2}:{Account}:event-bus/{bus}";
    private string ArchiveArn(string name) => $"arn:aws:events:{Region2}:{Account}:archive/{name}";

    private static FrameworkElement StateCell(string state) => StatusIndicator.Create(state switch { "ENABLED" or "COMPLETED" => "good", "RUNNING" or "STARTING" or "CANCELLING" => "warn", "FAILED" => "bad", _ => "stopped" }, Loc.T("ev.rs." + state));

    // ---- archives -------------------------------------------------------------------------------------------

    private FrameworkElement ArchivesSection()
    {
        Column<ArchiveInfo>[] columns =
        [
            new("name", Loc.T("ev.col.archive"), a => a.Name, 0, IsLink: true),
            new("bus", Loc.T("ev.col.bus"), a => a.Source.Split('/')[^1], 160),
            new("state", Loc.T("kit.status"), a => a.State, 130, Cell: a => StateCell(a.State), LiteralText: false),
            new("events", Loc.T("ev.col.events"), a => K.Num(a.Events), 110, Mono: true, Sort: a => a.Events),
            new("size", Loc.T("ev.col.size"), a => K.Bytes(a.Bytes), 110, Mono: true, Sort: a => a.Bytes),
            new("retention", Loc.T("ev.col.retention"), a => a.Retention == 0 ? Loc.T("ev.retention.forever") : Loc.T("ev.retention.days", a.Retention), 140, LiteralText: false, Default: false, Sort: a => a.Retention == 0 ? int.MaxValue : a.Retention),
        ];
        _archiveList = new ListView<ArchiveInfo>(this, Loc.T("ev.nav.archives"), columns, a => a.Name, "ev.archives", Loc.T("ev.archives.filter"), Loc.T("ev.archives.empty"), () => Ops.ArchivesAsync(), ArchiveDetails);
        _archiveList.Table.EmptyAction = (Loc.T("ev.archive.create"), CreateArchive);
        var table = _archiveList.Table;
        table.BulkActions.Add(new(Loc.T("ev.replay.start"), s => StartReplay(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteArchives(s)));
        OnReload(() => _ = _archiveList.ReloadAsync(true));
        _ = _archiveList.ReloadAsync(false);
        var create = Ui.Action(Loc.T("ev.archive.create"), CreateArchive, "Filled", 0xe145);
        return Frame(Loc.T("ev.nav.archives"), Loc.T("ev.archives.help"), _archiveList.Split, null, () => Show(Loc.T("ev.title"), Ui.Text(Loc.T("ev.archives.help"))), table.RefreshButton(), table.ActionsButton(), create);
    }

    private void CreateArchive()
    {
        if (_buses.Count == 0 && Client is not null) _ = LoadBusesThenRebuild(CurrentSection);
        var name = K.Line("", Loc.T("ev.col.archive")); name.MinWidth = 320;
        var bus = new Drop((_buses.Count == 0 ? [new BusInfo("default", "", "", "", default)] : _buses).Select(b => (b.Name, b.Name)).ToList(), _bus, Loc.T("ev.col.bus"), literal: true, minWidth: 220);
        var retention = new Drop([("0", Loc.T("ev.retention.forever")), ("1", Loc.T("ev.retention.days", 1)), ("7", Loc.T("ev.retention.days", 7)), ("30", Loc.T("ev.retention.days", 30)), ("365", Loc.T("ev.retention.days", 365))], "7", Loc.T("ev.col.retention"));
        var lab = new PatternLab(() => Client is null ? null : Ops, "", EventsOps.SampleEvent, 90);
        var body = new StackPanel { Children = { K.InfoCard(Loc.T("ev.archive.create"), Loc.T("ev.archive.create.info")), K.Field(Loc.T("ev.col.archive"), name, Loc.T("ev.archive.nameHint")), K.Field(Loc.T("ev.col.bus"), bus), K.Field(Loc.T("ev.col.retention"), retention), K.Field(Loc.T("ev.archive.pattern"), lab, Loc.T("ev.archive.patternHint")) } };
        Form(Loc.T("ev.archive.create"), body, Loc.T("kit.create"), async () =>
        {
            var n = name.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(n, @"^[\.\-_A-Za-z0-9]{1,48}$")) return Loc.T("ev.archive.nameBad");
            if (lab.Pattern.Text.Trim().Length > 0 && lab.Problem is { } p) return p;
            await Ops.CreateArchiveAsync(n, BusArn(bus.Value), lab.Pattern.Text.Trim().Length == 0 ? null : K.Compact(lab.Pattern.Text), int.Parse(retention.Value, CultureInfo.InvariantCulture));
            Say("good", Loc.T("ev.archive.created", n));
            return null;
        }, () => _ = _archiveList?.ReloadAsync(false), 760);
    }

    private async Task DeleteArchives(IReadOnlyList<ArchiveInfo> selected)
    {
        var facts = selected.Select(a => (Loc.T("ev.col.archive"), a.Name)).Append((Loc.T("ev.col.events"), K.Num(selected.Sum(a => a.Events)))).ToList();
        var ok = await Destroy(Loc.T("ev.archive.confirm", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("ev.archive.confirmWarn"), facts, async () => { foreach (var a in selected) await Ops.DeleteArchiveAsync(a.Name); });
        if (ok) { Say("good", Loc.T("ev.archive.deleted", string.Join(", ", selected.Select(a => a.Name)))); await _archiveList!.ReloadAsync(false); }
    }

    private FrameworkElement ArchiveDetails(ArchiveInfo archive)
    {
        var title = Ui.Heading(archive.Name); title.Tag = "literal";
        var replay = Ui.Action(Loc.T("ev.replay.start"), () => StartReplay(archive), "Filled", 0xe042);
        var delete = Ui.Action(Loc.T("kit.delete"), () => _ = DeleteArchives([archive]), "Quiet", 0xe872);
        var props = K.Props([(Loc.T("ev.col.bus"), archive.Source.Split('/')[^1], true), (Loc.T("ev.col.events"), K.Num(archive.Events), true), (Loc.T("ev.col.size"), K.Bytes(archive.Bytes), true),
            (Loc.T("ev.col.retention"), archive.Retention == 0 ? Loc.T("ev.retention.forever") : Loc.T("ev.retention.days", archive.Retention), false), (Loc.T("kit.created"), K.Time(archive.Created), true)], 2);
        return Ui.Scroll(new StackPanel { Margin = new Thickness(16, 12, 48, 16), Children = { title, StateCell(archive.State), new Border { Height = 8 }, K.Copyable(Loc.T("kit.arn"), ArchiveArn(archive.Name), Context), props, K.Buttons(replay, delete) } });
    }

    private void StartReplay(ArchiveInfo archive)
    {
        var name = K.Line("replay-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture), Loc.T("ev.col.replay")); name.MinWidth = 320;
        var window = new Drop([("1", Loc.T("ev.window.1h")), ("6", Loc.T("ev.window.6h")), ("24", Loc.T("ev.window.1d")), ("168", Loc.T("ev.window.7d"))], "24", Loc.T("ev.window"), minWidth: 200);
        Form(Loc.T("ev.replay.start"), new StackPanel { Children = { K.InfoCard(Loc.T("ev.replay.start"), Loc.T("ev.replay.info", archive.Name)), K.Field(Loc.T("ev.col.replay"), name, Loc.T("ev.replay.nameHint")), K.Field(Loc.T("ev.window"), window, Loc.T("ev.window.hint")) } }, Loc.T("ev.replay.go"), async () =>
        {
            var n = name.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(n, @"^[\.\-_A-Za-z0-9]{1,64}$")) return Loc.T("ev.replay.nameBad");
            var end = DateTimeOffset.UtcNow.AddMinutes(1);
            await Ops.StartReplayAsync(n, ArchiveArn(archive.Name), archive.Source, end.AddHours(-int.Parse(window.Value, CultureInfo.InvariantCulture)), end);
            Say("good", Loc.T("ev.replay.started", n));
            return null;
        }, () => Go("replays"));
    }

    // ---- replays --------------------------------------------------------------------------------------------

    private FrameworkElement ReplaysSection()
    {
        Column<ReplayInfo>[] columns =
        [
            new("name", Loc.T("ev.col.replay"), r => r.Name, 0, IsLink: true),
            new("state", Loc.T("kit.status"), r => r.State, 150, Cell: r => StateCell(r.State), LiteralText: false),
            new("archive", Loc.T("ev.col.archive"), r => r.Archive, 180),
            new("window", Loc.T("ev.col.window"), r => K.Time(r.Start) + " - " + K.Time(r.End), 0, Mono: true, Sort: r => r.Start),
            new("last", Loc.T("ev.col.last"), r => r.Last is { } t ? K.Time(t) : "-", 170, Mono: true, Default: false),
        ];
        _replayList = new ListView<ReplayInfo>(this, Loc.T("ev.nav.replays"), columns, r => r.Name, "ev.replays", Loc.T("ev.replays.filter"), Loc.T("ev.replays.empty"), () => Ops.ReplaysAsync(), ReplayDetails);
        var table = _replayList.Table;
        table.BulkActions.Add(new(Loc.T("ev.replay.cancel"), s => _ = CancelReplays(s)));
        OnReload(() => _ = _replayList.ReloadAsync(true));
        _ = _replayList.ReloadAsync(false);
        return Frame(Loc.T("ev.nav.replays"), Loc.T("ev.replays.help"), _replayList.Split, null, () => Show(Loc.T("ev.title"), Ui.Text(Loc.T("ev.replays.help"))), table.RefreshButton(), table.ActionsButton());
    }

    private async Task CancelReplays(IReadOnlyList<ReplayInfo> selected)
    {
        var running = selected.Where(r => r.State is "STARTING" or "RUNNING").ToList();
        if (running.Count == 0) { Say("warn", Loc.T("ev.replay.nothing")); return; }
        if (await Do(async () => { foreach (var r in running) await Ops.CancelReplayAsync(r.Name); }, Loc.T("ev.replay.cancelled", running.Count))) await _replayList!.ReloadAndReopenAsync();
    }

    private FrameworkElement ReplayDetails(ReplayInfo replay)
    {
        var title = Ui.Heading(replay.Name); title.Tag = "literal";
        var props = K.Props([(Loc.T("ev.col.archive"), replay.Archive, true), (Loc.T("ev.col.window"), K.Time(replay.Start) + " - " + K.Time(replay.End), true), (Loc.T("ev.col.last"), replay.Last is { } t ? K.Time(t) : "-", true),
            (Loc.T("ev.col.reason"), replay.Reason.Length == 0 ? "-" : replay.Reason, true)], 1);
        var cancel = Ui.Action(Loc.T("ev.replay.cancel"), () => _ = CancelReplays([replay]), "Outlined", 0xe5c9);
        cancel.IsEnabled = replay.State is "STARTING" or "RUNNING";
        return Ui.Scroll(new StackPanel { Margin = new Thickness(16, 12, 48, 16), Children = { title, StateCell(replay.State), new Border { Height = 8 }, props, K.Buttons(cancel) } });
    }
}
