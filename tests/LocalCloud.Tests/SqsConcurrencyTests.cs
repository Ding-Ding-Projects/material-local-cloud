using System.Collections.Concurrent;
using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class SqsConcurrencyTests : SqsTestBase
{
    private async Task SendManyAsync(string url, int count, Func<int, (string Group, string Dedup)?>? fifo = null)
    {
        var sqs = Sqs();
        for (var start = 0; start < count; start += 10)
        {
            var entries = Enumerable.Range(start, Math.Min(10, count - start)).Select(i =>
            {
                var f = fifo?.Invoke(i);
                return new SendMessageBatchRequestEntry { Id = "e" + i, MessageBody = i.ToString(), MessageGroupId = f?.Group, MessageDeduplicationId = f?.Dedup };
            }).ToList();
            var result = await sqs.SendMessageBatchAsync(new SendMessageBatchRequest { QueueUrl = url, Entries = entries });
            Assert.Empty(result.Failed);
        }
    }

    [Fact]
    public async Task Eight_receivers_share_one_hundred_messages_without_loss_or_duplicates()
    {
        var url = await QueueAsync("shared");
        await SendManyAsync(url, 100);
        var seen = new ConcurrentDictionary<string, int>();
        var deleted = 0;
        var receivers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            var sqs = Sqs();
            var until = DateTime.UtcNow.AddSeconds(40);
            while (Volatile.Read(ref deleted) < 100 && DateTime.UtcNow < until)
            {
                var got = (await sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MaxNumberOfMessages = 10, WaitTimeSeconds = 1, VisibilityTimeout = 120 })).Messages ?? [];
                foreach (var m in got)
                {
                    seen.AddOrUpdate(m.Body, 1, (_, n) => n + 1);
                    await sqs.DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = m.ReceiptHandle });
                    Interlocked.Increment(ref deleted);
                }
            }
        })).ToList();
        await Task.WhenAll(receivers);
        Assert.Equal(100, seen.Count);
        Assert.All(seen, p => Assert.Equal(1, p.Value));
        Assert.Equal(Enumerable.Range(0, 100).Select(i => i.ToString()).Order(), seen.Keys.Order());
    }

    [Fact]
    public async Task No_message_is_given_to_two_receivers_while_it_is_in_flight()
    {
        var url = await QueueAsync("inflight-shared");
        await SendManyAsync(url, 100);
        var taken = new ConcurrentBag<string>();
        var receivers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            var sqs = Sqs();
            while (true)
            {
                var got = (await sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MaxNumberOfMessages = 10, VisibilityTimeout = 600 })).Messages ?? [];
                if (got.Count == 0) return;
                foreach (var m in got) taken.Add(m.MessageId);
            }
        })).ToList();
        await Task.WhenAll(receivers);
        Assert.Equal(100, taken.Count);
        Assert.Equal(100, taken.Distinct().Count());
    }

    [Fact]
    public async Task Parallel_senders_lose_nothing()
    {
        var url = await QueueAsync("parallel-send");
        await Task.WhenAll(Enumerable.Range(0, 10).Select(w => Task.Run(async () =>
        {
            var sqs = Sqs();
            for (var i = 0; i < 20; i++) await sqs.SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = $"{w}-{i}" });
        })));
        var all = await DrainAsync(url, 200, 40);
        Assert.Equal(200, all.Select(m => m.Body).Distinct().Count());
    }

    [Fact]
    public async Task Parallel_receivers_see_each_fifo_group_in_send_order()
    {
        var url = await QueueAsync("order.fifo", new() { ["FifoQueue"] = "true" });
        const int groups = 3, perGroup = 15;
        await SendManyAsync(url, groups * perGroup, i => ("g" + i % groups, "d" + i));
        var order = new ConcurrentDictionary<string, List<int>>();
        var received = 0;
        var receivers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            var sqs = Sqs();
            var until = DateTime.UtcNow.AddSeconds(40);
            while (Volatile.Read(ref received) < groups * perGroup && DateTime.UtcNow < until)
            {
                var got = (await sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MaxNumberOfMessages = 4, WaitTimeSeconds = 1, VisibilityTimeout = 120, MessageSystemAttributeNames = ["MessageGroupId"] })).Messages ?? [];
                foreach (var m in got)
                {
                    var list = order.GetOrAdd(m.Attributes["MessageGroupId"], _ => []);
                    lock (list) list.Add(int.Parse(m.Body));
                    await Task.Delay(2);
                    await sqs.DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = m.ReceiptHandle });
                    Interlocked.Increment(ref received);
                }
            }
        })).ToList();
        await Task.WhenAll(receivers);
        Assert.Equal(groups * perGroup, received);
        foreach (var (group, list) in order)
        {
            Assert.Equal(perGroup, list.Count);
            Assert.Equal(list.Order().ToList(), list);
        }
    }

    [Fact]
    public async Task Parallel_fifo_senders_with_one_deduplication_id_store_one_message()
    {
        var url = await QueueAsync("dedup-race.fifo", new() { ["FifoQueue"] = "true" });
        var ids = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
            (await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "once", MessageGroupId = "g", MessageDeduplicationId = "only" })).MessageId)));
        Assert.Single(ids.Distinct());
        Assert.Single(await DrainAsync(url, 1, 3));
    }

    [Fact]
    public async Task Many_long_pollers_are_woken_by_matching_sends()
    {
        var url = await QueueAsync("pollers");
        var waiting = Enumerable.Range(0, 6).Select(_ => Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, WaitTimeSeconds = 20, VisibilityTimeout = 300 })).ToList();
        await Task.Delay(400);
        for (var i = 0; i < 6; i++) await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "w" + i });
        var results = await Task.WhenAll(waiting.Select(w => w.WaitAsync(TimeSpan.FromSeconds(10))));
        var bodies = results.SelectMany(r => r.Messages ?? []).Select(m => m.MessageId).ToList();
        Assert.Equal(6, bodies.Distinct().Count());
    }
}
