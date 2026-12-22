using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace BotKit.Tests;

public class BotRunnerTests
{
    [Fact]
    public async Task RunsSetupWorkAndCleanupForEachBot()
    {
        var events = new List<string>();
        var gate = new object();
        var scenario = new BotScenarioBuilder("basic")
            .Setup("setup", ctx => Task.CompletedTask)
            .Step("work", ctx =>
            {
                lock (gate) events.Add("work-" + ctx.BotIndex + "-" + ctx.Iteration);
                ctx.Counter("work.count");
                return Task.CompletedTask;
            })
            .Cleanup(ctx =>
            {
                lock (gate) events.Add("cleanup-" + ctx.BotIndex);
            })
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 2, Iterations = 3 });

        Assert.True(result.Passed, string.Join(";", result.ThresholdFailures));
        Assert.Equal(2, result.BotsSucceeded);
        Assert.Equal(0, result.BotsFailed);
        Assert.Equal(6, result.Iterations);
        Assert.Equal(6, result.Counters["work.count"]);
        Assert.Equal(2, events.Count(e => e.StartsWith("cleanup-")));
        Assert.Equal(3, events.Count(e => e == "work-0-1" || e == "work-0-2" || e == "work-0-3"));
        var step = Assert.Single(result.Steps, s => s.Name == "work");
        Assert.Equal(6, step.Attempts);
        Assert.Equal(6, step.Succeeded);
    }

    [Fact]
    public async Task RetriesUntilSuccessAndCountsRetries()
    {
        var attempts = new int[2];
        var scenario = new BotScenarioBuilder("retry")
            .Step("flaky", ctx =>
            {
                var count = Interlocked.Increment(ref attempts[ctx.BotIndex]);
                if (count < 3) throw new InvalidOperationException("not yet");
                return Task.CompletedTask;
            }, maxAttempts: 3, retryDelayMs: 1)
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 1, Iterations = 1 });

        Assert.True(result.Passed);
        Assert.Equal(1, result.BotsSucceeded);
        var step = Assert.Single(result.Steps, s => s.Name == "flaky");
        Assert.Equal(3, step.Attempts);
        Assert.Equal(1, step.Succeeded);
        Assert.Equal(2, step.Failed);
        Assert.Equal(2, step.Retries);
        Assert.Equal(0.6667, step.ErrorRate, 3);
    }

    [Fact]
    public async Task FailedStepMarksBotFailedAndRunsCleanup()
    {
        var cleanedUp = 0;
        var scenario = new BotScenarioBuilder("fail")
            .Setup("setup", ctx =>
            {
                ctx.RegisterCleanup(() => Interlocked.Increment(ref cleanedUp));
                return Task.CompletedTask;
            })
            .Step("boom", ctx => throw new InvalidOperationException("kaboom"))
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 1, Iterations = 1 });

        Assert.False(result.Passed);
        Assert.Equal(1, result.BotsFailed);
        Assert.Equal(1, cleanedUp);
        Assert.Equal(1, result.ErrorsTotal);
        Assert.Contains(result.Errors, e => e.Contains("kaboom"));
        Assert.Contains(result.Steps, s => s.Name == "boom" && s.Failed == 1);
    }

    [Fact]
    public async Task SetupFailureSkipsWork()
    {
        var workRuns = 0;
        var scenario = new BotScenarioBuilder("setup-fail")
            .Setup("setup", _ => throw new InvalidOperationException("login failed"))
            .Step("work", _ => { Interlocked.Increment(ref workRuns); return Task.CompletedTask; })
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 2 });

        Assert.Equal(2, result.BotsFailed);
        Assert.Equal(0, workRuns);
        Assert.Equal(0, result.Iterations);
    }

    [Fact]
    public async Task DurationModeLoopsUntilWindowEnds()
    {
        var runs = 0;
        var scenario = new BotScenarioBuilder("duration")
            .Setup("setup", _ => Task.CompletedTask)
            .Step("work", async ctx =>
            {
                Interlocked.Increment(ref runs);
                await ctx.DelayAsync(5);
            })
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions
        {
            Bots = 2,
            Duration = TimeSpan.FromMilliseconds(120),
            Iterations = 1,
        });

        Assert.True(result.BotsSucceeded >= 1);
        Assert.True(result.Iterations > 2, "iterations=" + result.Iterations);
        Assert.True(runs > 2);
        Assert.True(result.Elapsed >= TimeSpan.FromMilliseconds(100), "elapsed=" + result.Elapsed);
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(5), "elapsed=" + result.Elapsed);
    }

    [Fact]
    public async Task ExternalCancellationMarksCanceled()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scenario = new BotScenarioBuilder("cancel")
            .Step("wait", async ctx =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ctx.CancellationToken);
            })
            .Build();

        using var cts = new CancellationTokenSource();
        var runTask = new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 1 }, cts.Token);
        await started.Task;
        cts.Cancel();
        var result = await runTask;

        Assert.True(result.Canceled);
        Assert.Equal(1, result.BotsCanceled);
        Assert.False(result.Passed);
    }

    [Fact]
    public async Task StepTimeoutIsRecordedAsFailure()
    {
        var scenario = new BotScenarioBuilder("timeout")
            .Step("slow", async ctx => await Task.Delay(5000, ctx.CancellationToken), timeoutMs: 30)
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 1 });

        Assert.False(result.Passed);
        Assert.Equal(1, result.BotsFailed);
        Assert.Contains(result.Errors, e => e.Contains("timeout"));
    }

    [Fact]
    public async Task RampUpDelaysLaterBots()
    {
        var starts = new System.Collections.Concurrent.ConcurrentDictionary<int, DateTime>();
        var scenario = new BotScenarioBuilder("ramp")
            .Setup("setup", ctx =>
            {
                starts[ctx.BotIndex] = DateTime.UtcNow;
                return Task.CompletedTask;
            })
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions
        {
            Bots = 3,
            RampUpPerSecond = 20, // 50ms 间隔
        });

        Assert.Equal(3, result.BotsSucceeded);
        var ordered = starts.OrderBy(p => p.Key).Select(p => p.Value).ToList();
        Assert.True((ordered[2] - ordered[0]).TotalMilliseconds >= 70, "spread=" + (ordered[2] - ordered[0]).TotalMilliseconds);
    }

    [Fact]
    public async Task ThresholdFailuresAreReported()
    {
        var scenario = new BotScenarioBuilder("threshold")
            .Step("work", async ctx => await ctx.DelayAsync(10))
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions
        {
            Bots = 1,
            MaxP95Ms = 0.001,
            MaxP99Ms = 0.001,
            MinOperationsPerSecond = 1_000_000,
        });

        Assert.False(result.Passed);
        Assert.Contains(result.ThresholdFailures, f => f.Contains("p95"));
        Assert.Contains(result.ThresholdFailures, f => f.Contains("p99"));
        Assert.Contains(result.ThresholdFailures, f => f.Contains("throughput"));
    }

    [Fact]
    public async Task MaxErrorRateThresholdFailsOnErrors()
    {
        var scenario = new BotScenarioBuilder("error-rate")
            .Step("work", _ => throw new InvalidOperationException("x"))
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions
        {
            Bots = 1,
            MaxErrorRate = 0.1,
        });

        Assert.False(result.Passed);
        Assert.Contains(result.ThresholdFailures, f => f.Contains("errorRate"));
    }

    [Fact]
    public async Task MetricsPercentilesAreComputed()
    {
        var metrics = new LoadMetrics(100, 5);
        for (var i = 1; i <= 100; i++)
        {
            metrics.RecordAttempt("step", i, true, null, true);
        }

        var summary = Assert.Single(metrics.GetStepMetrics()).ToSummary();
        Assert.Equal(100, summary.Attempts);
        Assert.Equal(50.5, summary.P50Ms, 3);
        Assert.Equal(90.1, summary.P90Ms, 3);
        Assert.Equal(95.05, summary.P95Ms, 3);
        Assert.Equal(99.01, summary.P99Ms, 3);
        Assert.Equal(100, summary.MaxMs, 3);
        Assert.Equal(50.5, summary.AverageMs, 3);
    }

    [Fact]
    public async Task ScenarioStartAndFinishHooksWrapAllBots()
    {
        var events = new List<string>();
        var gate = new object();
        void Add(string e) { lock (gate) events.Add(e); }

        var scenario = new BotScenarioBuilder("hooks")
            .OnStart(() => Add("start"))
            .Setup("setup", ctx => { Add("setup-" + ctx.BotIndex); return Task.CompletedTask; })
            .Step("work", ctx => { Add("work-" + ctx.BotIndex); return Task.CompletedTask; })
            .OnFinish(() => Add("finish"))
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 2, Iterations = 2 });

        Assert.True(result.Passed);
        Assert.Equal("start", events[0]);
        Assert.Equal("finish", events[^1]);
        Assert.Equal(1, events.Count(e => e == "finish"));
        Assert.Equal(4, events.Count(e => e.StartsWith("work-")));
    }

    [Fact]
    public async Task ScenarioFinishRunsWhenOnStartFails()
    {
        var finished = false;
        var scenario = new BotScenarioBuilder("hooks-fail")
            .OnStart(() => throw new InvalidOperationException("boot failed"))
            .OnFinish(() => finished = true)
            .Build();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 1 }));
        Assert.True(finished);
    }

    [Fact]
    public void ReportWritersRenderTextAndJson()
    {
        var result = new LoadTestResult(
            "demo",
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc),
            TimeSpan.FromSeconds(1),
            2, 2, 0, 0, 4,
            new[] { new StepSummary("step", 4, 4, 0, 1, 4, 10, 9, 10, 11, 12, 13) },
            new Dictionary<string, long> { ["count"] = 4 },
            new[] { "step: err \"quoted\"\nline2" },
            4, 4, 0,
            Array.Empty<string>(),
            false);

        var text = ConsoleReportWriter.Format(result);
        Assert.Contains("scenario      : demo", text);
        Assert.Contains("result        : PASS", text);

        var json = JsonReportWriter.ToJson(result);
        Assert.Contains("\"scenario\":\"demo\"", json);
        Assert.Contains("\"name\":\"step\"", json);
        Assert.Contains("\"p95Ms\":11", json);
        Assert.Contains("\\\"quoted\\\"\\nline2", json);
        Assert.Contains("\"passed\":true", json);
    }
}
