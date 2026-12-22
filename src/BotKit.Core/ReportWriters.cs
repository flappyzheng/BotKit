#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BotKit
{
    /// <summary>把 LoadTestResult 渲染为可读控制台报告（兼容 netstandard2.1）。</summary>
    public static class ConsoleReportWriter
    {
        public static string Format(LoadTestResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("================ BotKit Load Test Report ================");
            sb.AppendLine("scenario      : " + result.Scenario);
            sb.AppendLine("started (UTC) : " + result.StartedAtUtc.ToString("yyyy-MM-dd HH:mm:ss.fff", inv));
            sb.AppendLine("elapsed       : " + result.Elapsed.TotalSeconds.ToString("0.000", inv) + "s");
            sb.AppendLine("bots          : " + result.BotsTotal + " (ok=" + result.BotsSucceeded + ", failed=" + result.BotsFailed + ", canceled=" + result.BotsCanceled + ")");
            sb.AppendLine("iterations    : " + result.Iterations);
            sb.AppendLine("operations    : " + result.Operations + " (" + result.OperationsPerSecond.ToString("0.##", inv) + "/s)");
            sb.AppendLine("attempts      : " + result.Attempts + ", errors=" + result.ErrorsTotal + ", errorRate=" + result.ErrorRate.ToString("0.0000", inv));
            sb.AppendLine();
            sb.AppendLine("steps:");
            sb.AppendLine(string.Format(inv, "  {0,-24} {1,9} {2,9} {3,7} {4,7} {5,9} {6,9} {7,9} {8,9} {9,9} {10,9}",
                "name", "attempts", "succeeded", "failed", "retries", "avg(ms)", "p50(ms)", "p90(ms)", "p95(ms)", "p99(ms)", "max(ms)"));
            foreach (var step in result.Steps)
            {
                sb.AppendLine(string.Format(inv, "  {0,-24} {1,9} {2,9} {3,7} {4,7} {5,9:0.###} {6,9:0.###} {7,9:0.###} {8,9:0.###} {9,9:0.###} {10,9:0.###}",
                    step.Name, step.Attempts, step.Succeeded, step.Failed, step.Retries,
                    step.AverageMs, step.P50Ms, step.P90Ms, step.P95Ms, step.P99Ms, step.MaxMs));
            }

            if (result.Counters.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("counters:");
                foreach (var pair in result.Counters)
                {
                    sb.AppendLine("  " + pair.Key + " = " + pair.Value);
                }
            }

            if (result.Errors.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("errors (sample):");
                foreach (var error in result.Errors)
                {
                    sb.AppendLine("  - " + error);
                }
            }

            sb.AppendLine();
            sb.AppendLine("result        : " + (result.Canceled ? "CANCELED" : result.Passed ? "PASS" : "FAIL"));
            if (result.ThresholdFailures.Count > 0)
            {
                sb.AppendLine("threshold failures:");
                foreach (var failure in result.ThresholdFailures)
                {
                    sb.AppendLine("  - " + failure);
                }
            }

            sb.AppendLine("=========================================================");
            return sb.ToString();
        }

        public static void Write(LoadTestResult result, Action<string>? sink = null)
        {
            var text = Format(result);
            if (sink != null) sink(text);
            else Console.Write(text);
        }
    }

    /// <summary>手工 JSON 序列化（无第三方依赖，数值使用 InvariantCulture）。</summary>
    public static class JsonReportWriter
    {
        public static string ToJson(LoadTestResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append('{');
            AppendString(sb, "scenario", result.Scenario); sb.Append(',');
            AppendString(sb, "startedAtUtc", result.StartedAtUtc.ToString("O", inv)); sb.Append(',');
            AppendString(sb, "finishedAtUtc", result.FinishedAtUtc.ToString("O", inv)); sb.Append(',');
            AppendNumber(sb, "elapsedSeconds", result.Elapsed.TotalSeconds); sb.Append(',');
            AppendRaw(sb, "botsTotal", result.BotsTotal.ToString(inv)); sb.Append(',');
            AppendRaw(sb, "botsSucceeded", result.BotsSucceeded.ToString(inv)); sb.Append(',');
            AppendRaw(sb, "botsFailed", result.BotsFailed.ToString(inv)); sb.Append(',');
            AppendRaw(sb, "botsCanceled", result.BotsCanceled.ToString(inv)); sb.Append(',');
            AppendRaw(sb, "iterations", result.Iterations.ToString(inv)); sb.Append(',');
            AppendRaw(sb, "operations", result.Operations.ToString(inv)); sb.Append(',');
            AppendNumber(sb, "operationsPerSecond", result.OperationsPerSecond); sb.Append(',');
            AppendRaw(sb, "attempts", result.Attempts.ToString(inv)); sb.Append(',');
            AppendRaw(sb, "errorsTotal", result.ErrorsTotal.ToString(inv)); sb.Append(',');
            AppendNumber(sb, "errorRate", result.ErrorRate); sb.Append(',');
            AppendBool(sb, "passed", result.Passed); sb.Append(',');
            AppendBool(sb, "canceled", result.Canceled); sb.Append(',');

            sb.Append("\"steps\":[");
            for (var i = 0; i < result.Steps.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var s = result.Steps[i];
                sb.Append('{');
                AppendString(sb, "name", s.Name); sb.Append(',');
                AppendRaw(sb, "attempts", s.Attempts.ToString(inv)); sb.Append(',');
                AppendRaw(sb, "succeeded", s.Succeeded.ToString(inv)); sb.Append(',');
                AppendRaw(sb, "failed", s.Failed.ToString(inv)); sb.Append(',');
                AppendRaw(sb, "retries", s.Retries.ToString(inv)); sb.Append(',');
                AppendNumber(sb, "averageMs", s.AverageMs); sb.Append(',');
                AppendNumber(sb, "p50Ms", s.P50Ms); sb.Append(',');
                AppendNumber(sb, "p90Ms", s.P90Ms); sb.Append(',');
                AppendNumber(sb, "p95Ms", s.P95Ms); sb.Append(',');
                AppendNumber(sb, "p99Ms", s.P99Ms); sb.Append(',');
                AppendNumber(sb, "maxMs", s.MaxMs);
                sb.Append('}');
            }

            sb.Append("],\"counters\":{");
            var firstCounter = true;
            foreach (var pair in result.Counters)
            {
                if (!firstCounter) sb.Append(',');
                firstCounter = false;
                AppendStringValue(sb, pair.Key);
                sb.Append(':'); sb.Append(pair.Value.ToString(inv));
            }

            sb.Append("},\"errors\":[");
            for (var i = 0; i < result.Errors.Count; i++)
            {
                if (i > 0) sb.Append(',');
                AppendStringValue(sb, result.Errors[i]);
            }

            sb.Append("],\"thresholdFailures\":[");
            for (var i = 0; i < result.ThresholdFailures.Count; i++)
            {
                if (i > 0) sb.Append(',');
                AppendStringValue(sb, result.ThresholdFailures[i]);
            }

            sb.Append("]}");
            return sb.ToString();
        }

        private static void AppendNumber(StringBuilder sb, string name, double value)
        {
            AppendStringValue(sb, name);
            sb.Append(':');
            if (double.IsNaN(value) || double.IsInfinity(value)) sb.Append("null");
            else sb.Append(value.ToString("0.######", CultureInfo.InvariantCulture));
        }

        private static void AppendString(StringBuilder sb, string name, string value)
        {
            AppendStringValue(sb, name);
            sb.Append(':');
            AppendStringValue(sb, value);
        }

        private static void AppendBool(StringBuilder sb, string name, bool value)
        {
            AppendStringValue(sb, name);
            sb.Append(':').Append(value ? "true" : "false");
        }

        private static void AppendRaw(StringBuilder sb, string name, string raw)
        {
            AppendStringValue(sb, name);
            sb.Append(':').Append(raw);
        }

        private static void AppendStringValue(StringBuilder sb, string value)
        {
            sb.Append('"');
            foreach (var ch in value)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(ch);
                        break;
                }
            }

            sb.Append('"');
        }
    }
}
