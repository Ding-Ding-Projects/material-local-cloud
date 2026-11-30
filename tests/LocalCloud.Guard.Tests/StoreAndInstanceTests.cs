using LocalCloud.Client.Guard;

namespace LocalCloud.Guard.Tests;

public sealed class StoreAndInstanceTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "mlc-drafts-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void Drafts_round_trip_and_are_sealed_on_disk()
    {
        var store = new DraftStore(_root);
        Assert.True(store.Save("page/one", "my unsaved edit"));
        Assert.Equal("my unsaved edit", store.Load("page/one"));
        foreach (var file in Directory.GetFiles(_root, "*.draft")) Assert.DoesNotContain("my unsaved edit", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        store.Clear("page/one");
        Assert.Null(store.Load("page/one"));
    }

    [Fact]
    public void A_corrupt_draft_is_set_aside_and_never_fatal()
    {
        var store = new DraftStore(_root);
        store.Save("k", "value");
        var file = Directory.GetFiles(_root, "*.draft").Single();
        File.WriteAllBytes(file, [1, 2, 3, 4, 5]);
        Assert.Null(store.Load("k"));
        Assert.Single(store.SetAsideFiles);
        Assert.True(store.Save("k", "again"));
        Assert.Equal("again", store.Load("k"));
    }

    [Fact]
    public void Drafts_are_bounded()
    {
        var store = new DraftStore(_root);
        Assert.False(store.Save("big", new string('x', DraftStore.MaxDraftBytes + 1)));
        for (var i = 0; i < DraftStore.MaxDrafts + 10; i++) store.Save("d" + i, "x");
        Assert.True(Directory.GetFiles(_root, "*.draft").Length <= DraftStore.MaxDrafts);
    }

    [Fact]
    public async Task A_second_launch_focuses_the_first_and_only_one_ever_starts()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        var focused = new TaskCompletionSource();
        using var first = SingleInstance.TryAcquire(name);
        Assert.NotNull(first);
        first!.FocusRequested += () => focused.TrySetResult();
        first.Listen();
        // A Windows mutex is owned per thread, so the second launch must come from another thread, as another process would.
        Assert.Null(await Task.Run(() => SingleInstance.TryAcquire(name)));
        await focused.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Concurrent_launches_leave_exactly_one_owner()
    {
        var name = "race-" + Guid.NewGuid().ToString("N");
        var results = new SingleInstance?[8];
        var release = new ManualResetEventSlim();
        var gate = new Barrier(results.Length);
        var threads = Enumerable.Range(0, results.Length).Select(i => new Thread(() =>
        {
            gate.SignalAndWait();
            results[i] = SingleInstance.TryAcquire(name, TimeSpan.FromMilliseconds(200));
            release.Wait();
        })).ToList();
        foreach (var t in threads) t.Start();
        Thread.Sleep(1500);
        Assert.Equal(1, results.Count(r => r is not null));
        release.Set();
        foreach (var t in threads) t.Join();
        foreach (var r in results) r?.Dispose();
    }
}
