#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace BotKit
{
    /// <summary>
    /// 通用多 Bot 负载驱动器：并发执行 Bot 场景，采集指标，判定阈值。
    /// 不依赖任何网络框架，具体连接/登录由场景自身或适配器（Fantasy / NetSync）提供。
    /// </summary>
    public sealed class BotRunner
    {
        public async Task<LoadTestResult> RunAsync(BotScenario scenario, LoadTestOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (scenario == null) throw new ArgumentNullException(nameof(scenario));
            options ??= new LoadTestOptions();
            Validate(options);

            var maxLatency = options.MaxLatencySamplesPerStep < 1 ? 1 : options.MaxLatencySamplesPerStep;
            var metrics = new LoadMetrics(maxLatency, options.MaxErrorSamples);
            var startUtc = BotClock.UtcNow;

            var externalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, options.CancellationToken);
            var deadlineCts = new CancellationTokenSource();
            var workCts = CancellationTokenSource.CreateLinkedTokenSource(externalCts.Token, deadlineCts.Token);
            var workToken = workCts.Token;

            var botCount = options.Bots;
            var durationMode = options.Duration > TimeSpan.Zero;
            var runState = new RunState();
            var tasks = new Task[botCount];

            try
            {
                if (scenario.OnStart != null)
                {
                    await scenario.OnStart().ConfigureAwait(false);
                }

                var launchStart = BotClock.UtcNow;
                for (var i = 0; i < botCount; i++)
                {
                    var index = i;
                    tasks[i] = Task.Run(() => RunBotAsync(scenario, options, metrics, index, workToken, launchStart, externalCts.Token, runState));
                }

                if (durationMode)
                {
                    var rampTotalMs = options.RampUpPerSecond > 0 && botCount > 1
                        ? (botCount - 1) * 1000.0 / options.RampUpPerSecond
                        : 0;
                    var totalMs = rampTotalMs + options.Duration.TotalMilliseconds;
                    var remaining = totalMs - BotClock.ElapsedMs(launchStart, BotClock.UtcNow);
                    if (remaining <= 0)
                    {
                        deadlineCts.Cancel();
                    }
                    else if (remaining < int.MaxValue)
                    {
                        deadlineCts.CancelAfter((int)Math.Ceiling(remaining));
                    }
                    else
                    {
                        deadlineCts.CancelAfter(int.MaxValue - 1);
                    }
                }

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            finally
            {
                if (scenario.OnFinish != null)
                {
                    try
                    {
                        await scenario.OnFinish().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        options.Log?.Invoke("[scenario] OnFinish failed: " + ex.Message);
                    }
                }
            }

            var finishedUtc = BotClock.UtcNow;
            var steps = new List<StepSummary>();
            var operations = 0L;
            foreach (var m in metrics.GetStepMetrics())
            {
                var summary = m.ToSummary();
                steps.Add(summary);
                if (!string.Equals(summary.Name, "think", StringComparison.Ordinal))
                {
                    operations += summary.Attempts;
                }
            }

            var iterations = Interlocked.Read(ref runState.TotalIterations);
            var elapsed = finishedUtc - startUtc;
            var thresholdFailures = EvaluateThresholds(options, steps, metrics.TotalAttempts, metrics.TotalErrors, operations, elapsed);
            var canceled = externalCts.IsCancellationRequested;

            return new LoadTestResult(
                scenario.Name,
                startUtc,
                finishedUtc,
                elapsed,
                botCount,
                runState.BotsSucceeded,
                runState.BotsFailed,
                runState.BotsCanceled,
                iterations,
                steps,
                metrics.GetCounters(),
                metrics.GetErrors(),
                operations,
                metrics.TotalAttempts,
                metrics.TotalErrors,
                thresholdFailures,
                canceled);
        }

        private static IReadOnlyList<string> EvaluateThresholds(LoadTestOptions options, List<StepSummary> steps, long attempts, long errors, long operations, TimeSpan elapsed)
        {
            var failures = new List<string>();
            if (options.MaxErrorRate.HasValue && attempts > 0)
            {
                var rate = (double)errors / attempts;
                if (rate > options.MaxErrorRate.Value)
                {
                    failures.Add(string.Format(CultureInfo.InvariantCulture, "errorRate {0:0.0000} > max {1:0.0000}", rate, options.MaxErrorRate.Value));
                }
            }

            if (options.MaxP95Ms.HasValue)
            {
                var worst = 0d;
                foreach (var step in steps) if (step.P95Ms > worst) worst = step.P95Ms;
                if (worst > options.MaxP95Ms.Value)
                {
                    failures.Add(string.Format(CultureInfo.InvariantCulture, "p95 {0:0.###}ms > max {1:0.###}ms", worst, options.MaxP95Ms.Value));
                }
            }

            if (options.MaxP99Ms.HasValue)
            {
                var worst = 0d;
                foreach (var step in steps) if (step.P99Ms > worst) worst = step.P99Ms;
                if (worst > options.MaxP99Ms.Value)
                {
                    failures.Add(string.Format(CultureInfo.InvariantCulture, "p99 {0:0.###}ms > max {1:0.###}ms", worst, options.MaxP99Ms.Value));
                }
            }

            if (options.MinOperationsPerSecond.HasValue)
            {
                var throughput = elapsed.TotalSeconds <= 0 ? 0 : operations / elapsed.TotalSeconds;
                if (throughput < options.MinOperationsPerSecond.Value)
                {
                    failures.Add(string.Format(CultureInfo.InvariantCulture, "throughput {0:0.###}/s < min {1:0.###}/s", throughput, options.MinOperationsPerSecond.Value));
                }
            }

            return failures;
        }

        private async Task RunBotAsync(BotScenario scenario, LoadTestOptions options, LoadMetrics metrics, int index, CancellationToken workToken, DateTime launchStart, CancellationToken externalToken, RunState state)
        {
            if (options.RampUpPerSecond > 0 && index > 0)
            {
                var targetMs = index * 1000.0 / options.RampUpPerSecond;
                var delayMs = targetMs - BotClock.ElapsedMs(launchStart, BotClock.UtcNow);
                if (delayMs > 0)
                {
                    try
                    {
                        await Task.Delay((int)Math.Min(Math.Ceiling(delayMs), int.MaxValue - 1), workToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        state.Increment(BotOutcome.Canceled);
                        return;
                    }
                }
            }

            var account = options.AccountPrefix + "-" + (index + 1).ToString("D4", CultureInfo.InvariantCulture);
            var botId = "bot-" + (index + 1).ToString("D4", CultureInfo.InvariantCulture);
            var random = new Random(unchecked(options.Seed + index * 7919));
            var context = new BotContext(index, botId, account, options.Services, random, workToken, metrics);
            if (scenario.Cleanup != null)
            {
                context.RegisterCleanup(scenario.Cleanup);
            }

            try
            {
                options.OnBotCreated?.Invoke(context);
            }
            catch (Exception ex)
            {
                options.Log?.Invoke("[" + botId + "] OnBotCreated failed: " + ex.Message);
                await RunCleanupsSafelyAsync(context, options).ConfigureAwait(false);
                state.Increment(BotOutcome.Failed);
                return;
            }

            var outcome = BotOutcome.Succeeded;
            try
            {
                foreach (var step in scenario.Setup)
                {
                    if (workToken.IsCancellationRequested)
                    {
                        outcome = externalToken.IsCancellationRequested ? BotOutcome.Canceled : BotOutcome.Failed;
                        goto Cleanup;
                    }

                    if (!await ExecuteStepAsync(step, context, options, workToken).ConfigureAwait(false))
                    {
                        outcome = externalToken.IsCancellationRequested
                            ? BotOutcome.Canceled
                            : workToken.IsCancellationRequested ? BotOutcome.Canceled : BotOutcome.Failed;
                        goto Cleanup;
                    }
                }

                if (scenario.HasWork)
                {
                    var iteration = 0L;
                    while (true)
                    {
                        if (workToken.IsCancellationRequested)
                        {
                            outcome = externalToken.IsCancellationRequested ? BotOutcome.Canceled : BotOutcome.Succeeded;
                            break;
                        }

                        if (options.Duration <= TimeSpan.Zero && iteration >= options.Iterations)
                        {
                            break;
                        }
                        iteration++;
                        context.Iteration = iteration;
                        var workFailed = false;
                        foreach (var step in scenario.Work)
                        {
                            if (workToken.IsCancellationRequested)
                            {
                                outcome = externalToken.IsCancellationRequested ? BotOutcome.Canceled : BotOutcome.Succeeded;
                                goto Cleanup;
                            }

                            if (step.IsThink)
                            {
                                try
                                {
                                    await step.Execute(context).ConfigureAwait(false);
                                }
                                catch (OperationCanceledException) when (workToken.IsCancellationRequested)
                                {
                                    outcome = externalToken.IsCancellationRequested ? BotOutcome.Canceled : BotOutcome.Succeeded;
                                    goto Cleanup;
                                }

                                continue;
                            }

                            if (!await ExecuteStepAsync(step, context, options, workToken).ConfigureAwait(false))
                            {
                                if (workToken.IsCancellationRequested)
                                {
                                    outcome = externalToken.IsCancellationRequested ? BotOutcome.Canceled : BotOutcome.Succeeded;
                                    goto Cleanup;
                                }

                                outcome = BotOutcome.Failed;
                                workFailed = true;
                                break;
                            }
                        }

                        if (workFailed) goto Cleanup;

                        Interlocked.Increment(ref state.TotalIterations);
                        if (options.IterationIntervalMs > 0 && workToken.IsCancellationRequested == false)
                        {
                            // 只在迭代间插入间隔；duration 模式下若已到窗口则取消。
                            try
                            {
                                await Task.Delay(options.IterationIntervalMs, workToken).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                outcome = externalToken.IsCancellationRequested ? BotOutcome.Canceled : BotOutcome.Succeeded;
                                goto Cleanup;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                options.Log?.Invoke("[" + botId + "] unhandled: " + ex.Message);
                outcome = BotOutcome.Failed;
            }

        Cleanup:
            await RunCleanupsSafelyAsync(context, options).ConfigureAwait(false);
            state.Increment(outcome);
        }

        private static async Task RunCleanupsSafelyAsync(BotContext context, LoadTestOptions options)
        {
            try
            {
                var cleanupTask = context.RunCleanupsAsync();
                if (options.CleanupTimeout <= TimeSpan.Zero)
                {
                    await cleanupTask.ConfigureAwait(false);
                    return;
                }

                var completed = await Task.WhenAny(cleanupTask, Task.Delay(options.CleanupTimeout)).ConfigureAwait(false);
                if (completed == cleanupTask)
                {
                    await cleanupTask.ConfigureAwait(false);
                }
                else
                {
                    options.Log?.Invoke("[" + context.BotId + "] cleanup timed out after " + options.CleanupTimeout.TotalMilliseconds + "ms");
                    _ = cleanupTask.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
                }
            }
            catch (Exception ex)
            {
                options.Log?.Invoke("[" + context.BotId + "] cleanup failed: " + ex.Message);
            }
        }

        private static async Task<bool> ExecuteStepAsync(BotStep step, BotContext context, LoadTestOptions options, CancellationToken workToken)
        {
            var metrics = context.Metrics;
            for (var attempt = 1; attempt <= step.MaxAttempts; attempt++)
            {
                if (workToken.IsCancellationRequested) return false;

                if (attempt > 1 && step.RetryDelayMs > 0)
                {
                    try { await Task.Delay(step.RetryDelayMs, workToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return false; }
                }

                using var timeoutCts = step.TimeoutMs > 0
                    ? CancellationTokenSource.CreateLinkedTokenSource(workToken)
                    : null;
                if (timeoutCts != null) timeoutCts.CancelAfter(step.TimeoutMs);
                context.CancellationToken = timeoutCts?.Token ?? workToken;

                var started = BotClock.UtcNow;
                var succeeded = false;
                string? error = null;
                try
                {
                    await step.Execute(context).ConfigureAwait(false);
                    succeeded = true;
                }
                catch (OperationCanceledException) when (workToken.IsCancellationRequested)
                {
                    error = "canceled";
                }
                catch (OperationCanceledException ex) when (step.TimeoutMs > 0 && timeoutCts != null && timeoutCts.IsCancellationRequested)
                {
                    error = "timeout after " + step.TimeoutMs + "ms";
                    _ = ex;
                }
                catch (Exception ex)
                {
                    error = ex.GetType().Name + ": " + ex.Message;
                }

                var elapsedMs = BotClock.ElapsedMs(started, BotClock.UtcNow);
                var canceled = !succeeded && workToken.IsCancellationRequested;
                if (!canceled)
                {
                    metrics.RecordAttempt(step.Name, elapsedMs, succeeded, error, step.RecordMetrics);
                }

                if (succeeded) return true;
                if (canceled) return false;
                if (attempt < step.MaxAttempts)
                {
                    metrics.RecordRetry(step.Name);
                    continue;
                }

                options.Log?.Invoke("[" + context.BotId + "] step '" + step.Name + "' failed: " + error);
            }

            return false;
        }

        private static void Validate(LoadTestOptions options)
        {
            if (options.Bots < 1) throw new ArgumentOutOfRangeException(nameof(options), "Bots must be >= 1");
            if (options.Iterations < 1) throw new ArgumentOutOfRangeException(nameof(options), "Iterations must be >= 1");
            if (options.Duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "Duration must be >= 0");
            if (options.RampUpPerSecond < 0) throw new ArgumentOutOfRangeException(nameof(options), "RampUpPerSecond must be >= 0");
            if (options.IterationIntervalMs < 0) throw new ArgumentOutOfRangeException(nameof(options), "IterationIntervalMs must be >= 0");
        }

        private sealed class RunState
        {
            public long TotalIterations;
            public int BotsSucceeded;
            public int BotsFailed;
            public int BotsCanceled;

            public void Increment(BotOutcome outcome)
            {
                switch (outcome)
                {
                    case BotOutcome.Succeeded: Interlocked.Increment(ref BotsSucceeded); break;
                    case BotOutcome.Failed: Interlocked.Increment(ref BotsFailed); break;
                    default: Interlocked.Increment(ref BotsCanceled); break;
                }
            }
        }

        private enum BotOutcome
        {
            Succeeded,
            Failed,
            Canceled,
        }
    }
}
