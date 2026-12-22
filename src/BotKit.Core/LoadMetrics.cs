#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace BotKit
{
    /// <summary>线程安全的步骤耗时与计数采集器。</summary>
    public sealed class LoadMetrics
    {
        private readonly object _gate = new object();
        private readonly int _maxSamplesPerStep;
        private readonly int _maxErrorSamples;
        private readonly Dictionary<string, StepMetrics> _steps = new Dictionary<string, StepMetrics>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _counters = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly List<string> _errors = new List<string>();
        private long _totalErrors;
        private long _totalAttempts;

        public LoadMetrics(int maxSamplesPerStep = 100_000, int maxErrorSamples = 50)
        {
            _maxSamplesPerStep = maxSamplesPerStep < 1 ? 1 : maxSamplesPerStep;
            _maxErrorSamples = maxErrorSamples < 0 ? 0 : maxErrorSamples;
        }

        public long TotalAttempts => Interlocked.Read(ref _totalAttempts);

        public long TotalErrors => Interlocked.Read(ref _totalErrors);

        public void RecordAttempt(string step, double elapsedMs, bool succeeded, string? error, bool recordLatency)
        {
            Interlocked.Increment(ref _totalAttempts);
            if (!succeeded) Interlocked.Increment(ref _totalErrors);

            lock (_gate)
            {
                if (!_steps.TryGetValue(step, out var metrics))
                {
                    metrics = new StepMetrics(step, _maxSamplesPerStep);
                    _steps[step] = metrics;
                }

                metrics.Record(elapsedMs, succeeded, recordLatency);
                if (!succeeded && !string.IsNullOrEmpty(error) && _errors.Count < _maxErrorSamples)
                {
                    _errors.Add(step + ": " + error);
                }
            }
        }

        public void IncrementCounter(string name, long delta = 1)
        {
            if (string.IsNullOrEmpty(name)) return;
            lock (_gate)
            {
                if (!_counters.TryGetValue(name!, out var current)) current = 0;
                _counters[name!] = current + delta;
            }
        }

        public void RecordRetry(string step)
        {
            lock (_gate)
            {
                if (!_steps.TryGetValue(step, out var metrics))
                {
                    metrics = new StepMetrics(step, _maxSamplesPerStep);
                    _steps[step] = metrics;
                }

                metrics.IncrementRetries();
            }
        }

        public IReadOnlyList<StepMetrics> GetStepMetrics()
        {
            lock (_gate)
            {
                var list = new List<StepMetrics>(_steps.Values);
                list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                return list;
            }
        }

        public IReadOnlyDictionary<string, long> GetCounters()
        {
            lock (_gate)
            {
                return new Dictionary<string, long>(_counters, StringComparer.Ordinal);
            }
        }

        public IReadOnlyList<string> GetErrors()
        {
            lock (_gate)
            {
                return _errors.ToArray();
            }
        }
    }

    /// <summary>单个步骤的统计快照（延迟单位为毫秒）。</summary>
    public sealed class StepMetrics
    {
        private readonly string _name;
        private readonly int _maxSamples;
        private double[] _samples;
        private int _sampleCount;
        private int _sampleCursor;
        private long _attempts;
        private long _succeeded;
        private long _failed;
        private long _retries;
        private long _recordedAttempts;
        private double _latencySum;
        private double _latencyMax;

        internal StepMetrics(string name, int maxSamples)
        {
            _name = name;
            _maxSamples = maxSamples;
            _samples = new double[Math.Min(1024, maxSamples)];
        }

        public string Name => _name;

        public long Attempts => _attempts;

        public long Succeeded => _succeeded;

        public long Failed => _failed;

        public long Retries => _retries;

        /// <summary>首次尝试时 +1；重试时 +1。</summary>
        public long Operations => _attempts;

        public int LatencySampleCount => _sampleCount;

        public double AverageMs => _recordedAttempts == 0 ? 0 : _latencySum / _recordedAttempts;

        public double MaxMs => _latencyMax;

        internal void Record(double elapsedMs, bool succeeded, bool recordLatency)
        {
            _attempts++;
            if (succeeded) _succeeded++;
            else _failed++;

            if (!recordLatency) return;

            _recordedAttempts++;
            _latencySum += elapsedMs;
            if (elapsedMs > _latencyMax) _latencyMax = elapsedMs;

            if (_sampleCount < _samples.Length)
            {
                _samples[_sampleCount++] = elapsedMs;
                return;
            }

            if (_samples.Length < _maxSamples)
            {
                var next = new double[Math.Min(_maxSamples, _samples.Length * 2)];
                Array.Copy(_samples, next, _samples.Length);
                next[_samples.Length] = elapsedMs;
                _samples = next;
                _sampleCount = _samples.Length;
                return;
            }

            _samples[_sampleCursor] = elapsedMs;
            _sampleCursor = (_sampleCursor + 1) % _samples.Length;
        }

        public void IncrementRetries()
        {
            _retries++;
        }

        public StepSummary ToSummary()
        {
            var sorted = new double[_sampleCount];
            Array.Copy(_samples, sorted, _sampleCount);
            Array.Sort(sorted);
            return new StepSummary(
                _name,
                _attempts,
                _succeeded,
                _failed,
                _retries,
                _sampleCount,
                _recordedAttempts == 0 ? 0 : _latencySum / _recordedAttempts,
                Percentile(sorted, 0.50),
                Percentile(sorted, 0.90),
                Percentile(sorted, 0.95),
                Percentile(sorted, 0.99),
                _latencyMax);
        }

        internal static double Percentile(double[] sorted, double percentile)
        {
            if (sorted.Length == 0) return 0;
            if (sorted.Length == 1) return sorted[0];
            var rank = percentile * (sorted.Length - 1);
            var lower = (int)Math.Floor(rank);
            var upper = (int)Math.Ceiling(rank);
            if (lower < 0) lower = 0;
            if (upper >= sorted.Length) upper = sorted.Length - 1;
            if (lower == upper) return sorted[lower];
            var weight = rank - lower;
            return sorted[lower] + (sorted[upper] - sorted[lower]) * weight;
        }
    }

    /// <summary>步骤统计汇总（不可变）。</summary>
    public sealed class StepSummary
    {
        public StepSummary(string name, long attempts, long succeeded, long failed, long retries, int latencySamples, double averageMs, double p50Ms, double p90Ms, double p95Ms, double p99Ms, double maxMs)
        {
            Name = name;
            Attempts = attempts;
            Succeeded = succeeded;
            Failed = failed;
            Retries = retries;
            LatencySamples = latencySamples;
            AverageMs = averageMs;
            P50Ms = p50Ms;
            P90Ms = p90Ms;
            P95Ms = p95Ms;
            P99Ms = p99Ms;
            MaxMs = maxMs;
        }

        public string Name { get; }

        public long Attempts { get; }

        public long Succeeded { get; }

        public long Failed { get; }

        public long Retries { get; }

        public int LatencySamples { get; }

        public double AverageMs { get; }

        public double P50Ms { get; }

        public double P90Ms { get; }

        public double P95Ms { get; }

        public double P99Ms { get; }

        public double MaxMs { get; }

        public double ErrorRate => Attempts == 0 ? 0 : (double)Failed / Attempts;
    }

    /// <summary>Stopwatch 包装：netstandard2.1 下使用 DateTime.UtcNow 计算耗时。</summary>
    internal static class BotClock
    {
        public static DateTime UtcNow => DateTime.UtcNow;

        public static double ElapsedMs(DateTime start, DateTime end)
        {
            return (end - start).TotalMilliseconds;
        }
    }
}
