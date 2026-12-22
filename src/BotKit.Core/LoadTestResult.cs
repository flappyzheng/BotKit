#nullable enable
using System;
using System.Collections.Generic;

namespace BotKit
{
    /// <summary>压测结果快照。</summary>
    public sealed class LoadTestResult
    {
        public LoadTestResult(
            string scenario,
            DateTime startedAtUtc,
            DateTime finishedAtUtc,
            TimeSpan elapsed,
            int botsTotal,
            int botsSucceeded,
            int botsFailed,
            int botsCanceled,
            long iterations,
            IReadOnlyList<StepSummary> steps,
            IReadOnlyDictionary<string, long> counters,
            IReadOnlyList<string> errors,
            long operations,
            long attempts,
            long errorsTotal,
            IReadOnlyList<string> thresholdFailures,
            bool canceled)
        {
            Scenario = scenario;
            StartedAtUtc = startedAtUtc;
            FinishedAtUtc = finishedAtUtc;
            Elapsed = elapsed;
            BotsTotal = botsTotal;
            BotsSucceeded = botsSucceeded;
            BotsFailed = botsFailed;
            BotsCanceled = botsCanceled;
            Iterations = iterations;
            Steps = steps;
            Counters = counters;
            Errors = errors;
            Operations = operations;
            Attempts = attempts;
            ErrorsTotal = errorsTotal;
            ThresholdFailures = thresholdFailures;
            Canceled = canceled;
        }

        public string Scenario { get; }

        public DateTime StartedAtUtc { get; }

        public DateTime FinishedAtUtc { get; }

        public TimeSpan Elapsed { get; }

        public int BotsTotal { get; }

        public int BotsSucceeded { get; }

        public int BotsFailed { get; }

        public int BotsCanceled { get; }

        public long Iterations { get; }

        public IReadOnlyList<StepSummary> Steps { get; }

        public IReadOnlyDictionary<string, long> Counters { get; }

        public IReadOnlyList<string> Errors { get; }

        /// <summary>非 think 步骤的总尝试次数。</summary>
        public long Operations { get; }

        public long Attempts { get; }

        public long ErrorsTotal { get; }

        public IReadOnlyList<string> ThresholdFailures { get; }

        public bool Canceled { get; }

        public double ErrorRate => Attempts == 0 ? 0 : (double)ErrorsTotal / Attempts;

        public double OperationsPerSecond => Elapsed.TotalSeconds <= 0 ? 0 : Operations / Elapsed.TotalSeconds;

        public bool Passed => !Canceled && ThresholdFailures.Count == 0 && BotsFailed == 0;

        public double WorstP95Ms
        {
            get
            {
                var max = 0d;
                foreach (var step in Steps)
                {
                    if (step.P95Ms > max) max = step.P95Ms;
                }

                return max;
            }
        }

        public double WorstP99Ms
        {
            get
            {
                var max = 0d;
                foreach (var step in Steps)
                {
                    if (step.P99Ms > max) max = step.P99Ms;
                }

                return max;
            }
        }
    }
}
