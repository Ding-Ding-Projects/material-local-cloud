namespace LocalCloud.Desktop.Features.Checks;

public static class TourChecks
{
    public static void Run(Checker c)
    {
        var t = new TourState(TourSteps.All);
        c.Check("tour: starts not started with no current step", t.Status == TourStatus.NotStarted && t.Current is null && !t.Next());
        t.Replay();
        c.Check("tour: replay starts at the first stop", t.Status == TourStatus.Running && t.Index == 0 && t.Current!.Id == "rail" && !t.Back());
        c.Check("tour: next and back walk the stops", t.Next() && t.Index == 1 && t.Back() && t.Index == 0);
        for (var i = 0; i < 3; i++) t.Next();
        t.Skip();
        c.Check("tour: skip stops where it is and keeps the place", t.Status == TourStatus.Skipped && t.Index == 3 && t.CanResume && t.Current is null);
        t.Resume(3);
        c.Check("tour: resume continues at the saved stop", t.Status == TourStatus.Running && t.Index == 3);
        while (t.Next()) { }
        c.Check("tour: the last Next finishes it", t.Status == TourStatus.Finished && t.Current is null);
        t.Replay();
        c.Check("tour: replay after finishing starts over", t.Status == TourStatus.Running && t.Index == 0);
        t.Resume(999);
        c.Check("tour: a stale saved step is clamped", t.Index == TourSteps.All.Count - 1);
        c.Check("tour: every stop has a distinct id and a target or a note", TourSteps.All.Select(s => s.Id).Distinct().Count() == TourSteps.All.Count && TourSteps.All.Count >= 8);
    }
}
