#nullable enable
using System.Globalization;
using BotKit;

namespace BotKit.Cli;

internal sealed class CliOptions
{
    public List<string> Plugins { get; } = new();
    public List<string> ExtraArgs { get; } = new();
    public bool List { get; set; }
    public bool Help { get; set; }
    public string? Scenario { get; set; }
    public int Bots { get; set; } = 1;
    public int Iterations { get; set; } = 1;
    public double DurationSeconds { get; set; }
    public double RampUpPerSecond { get; set; }
    public int IterationIntervalMs { get; set; }
    public double? MaxErrorRate { get; set; }
    public double? MaxP95Ms { get; set; }
    public double? MaxP99Ms { get; set; }
    public double? MinOpsPerSecond { get; set; }
    public string AccountPrefix { get; set; } = "bot";
    public int Seed { get; set; } = 12345;
    public string? ReportPath { get; set; }
    public int CleanupTimeoutSeconds { get; set; } = 10;
    public bool Verbose { get; set; }
}

internal static class Program
{
    private static readonly HashSet<string> KnownOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "plugin", "list", "scenario", "bots", "iterations", "duration", "ramp", "interval",
        "max-error-rate", "max-p95-ms", "max-p99-ms", "min-ops", "account-prefix", "seed",
        "report", "cleanup-timeout", "verbose", "help", "h",
    };

    public static async Task<int> Main(string[] args)
    {
        CliOptions options;
        try
        {
            options = ParseArgs(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("参数错误: " + ex.Message);
            PrintHelp();
            return 2;
        }

        if (options.Help)
        {
            PrintHelp();
            return 0;
        }

        using var catalog = new PluginCatalog();
        foreach (var plugin in options.Plugins)
        {
            try
            {
                catalog.LoadPlugin(plugin);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("加载插件失败 " + plugin + ": " + ex.Message);
                return 2;
            }
        }

        // 内置 smoke 场景，方便无插件时自检。
        var providers = new List<IBotScenarioProvider>(catalog.Providers)
        {
            new SmokeScenarioProvider(),
        };

        if (options.List)
        {
            foreach (var provider in providers.OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                Console.WriteLine(provider.Name);
            }

            return 0;
        }

        var scenarioName = options.Scenario ?? (providers.Count == 1 ? providers[0].Name : null);
        if (string.IsNullOrWhiteSpace(scenarioName))
        {
            Console.Error.WriteLine("必须指定 --scenario（可用 --list 查看已加载场景）");
            return 2;
        }

        var selected = providers.FirstOrDefault(p => string.Equals(p.Name, scenarioName, StringComparison.OrdinalIgnoreCase));
        if (selected == null)
        {
            Console.Error.WriteLine("未找到场景 '" + scenarioName + "'，已加载场景: " + string.Join(", ", providers.Select(p => p.Name)));
            return 2;
        }

        var scenarioArgs = new ScenarioArgs();
        foreach (var raw in options.ExtraArgs)
        {
            var eq = raw.IndexOf('=');
            if (eq > 0)
            {
                scenarioArgs.Set(raw.Substring(0, eq), raw.Substring(eq + 1));
            }
            else
            {
                scenarioArgs.Set(raw, "true");
            }
        }

        BotScenario scenario;
        try
        {
            scenario = selected.Create(scenarioArgs);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("创建场景失败: " + ex.Message);
            return 2;
        }

        var loadOptions = new LoadTestOptions
        {
            Bots = options.Bots,
            Iterations = options.Iterations,
            Duration = TimeSpan.FromSeconds(options.DurationSeconds),
            RampUpPerSecond = options.RampUpPerSecond,
            IterationIntervalMs = options.IterationIntervalMs,
            CleanupTimeout = TimeSpan.FromSeconds(options.CleanupTimeoutSeconds),
            MaxErrorRate = options.MaxErrorRate,
            MaxP95Ms = options.MaxP95Ms,
            MaxP99Ms = options.MaxP99Ms,
            MinOperationsPerSecond = options.MinOpsPerSecond,
            AccountPrefix = options.AccountPrefix,
            Seed = options.Seed,
            Log = options.Verbose ? Console.WriteLine : null,
        };

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var runner = new BotRunner();
        LoadTestResult result;
        try
        {
            result = await runner.RunAsync(scenario, loadOptions, cts.Token);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("运行失败: " + ex.Message);
            return 1;
        }

        ConsoleReportWriter.Write(result);

        if (!string.IsNullOrWhiteSpace(options.ReportPath))
        {
            var reportPath = Path.GetFullPath(options.ReportPath);
            var directory = Path.GetDirectoryName(reportPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var isJson = reportPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            await File.WriteAllTextAsync(reportPath, isJson ? JsonReportWriter.ToJson(result) : ConsoleReportWriter.Format(result));
            Console.WriteLine("report written: " + reportPath);
        }

        return result.Passed ? 0 : 1;
    }

    private static CliOptions ParseArgs(string[] args)
    {
        var options = new CliOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException("未知参数: " + arg);
            }

            var body = arg.Substring(2);
            string? inlineValue = null;
            var eq = body.IndexOf('=');
            if (eq >= 0)
            {
                inlineValue = body.Substring(eq + 1);
                body = body.Substring(0, eq);
            }

            var isFlag = body.Equals("list", StringComparison.OrdinalIgnoreCase)
                || body.Equals("help", StringComparison.OrdinalIgnoreCase)
                || body.Equals("h", StringComparison.OrdinalIgnoreCase)
                || body.Equals("verbose", StringComparison.OrdinalIgnoreCase);

            string NextValue()
            {
                if (inlineValue != null) return inlineValue;
                if (i + 1 >= args.Length) throw new ArgumentException("参数 --" + body + " 缺少值");
                return args[++i];
            }

            if (!KnownOptions.Contains(body))
            {
                // 透传给场景的自定义参数。
                if (inlineValue != null)
                {
                    options.ExtraArgs.Add(body + "=" + inlineValue);
                }
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    options.ExtraArgs.Add(body + "=" + args[++i]);
                }
                else
                {
                    options.ExtraArgs.Add(body);
                }

                continue;
            }

            switch (body.ToLowerInvariant())
            {
                case "plugin":
                    options.Plugins.Add(NextValue());
                    break;
                case "list":
                    options.List = true;
                    break;
                case "help":
                case "h":
                    options.Help = true;
                    break;
                case "verbose":
                    options.Verbose = true;
                    break;
                case "scenario":
                    options.Scenario = NextValue();
                    break;
                case "bots":
                    options.Bots = ParseInt(NextValue(), "bots");
                    break;
                case "iterations":
                    options.Iterations = ParseInt(NextValue(), "iterations");
                    break;
                case "duration":
                    options.DurationSeconds = ParseDouble(NextValue(), "duration");
                    break;
                case "ramp":
                    options.RampUpPerSecond = ParseDouble(NextValue(), "ramp");
                    break;
                case "interval":
                    options.IterationIntervalMs = ParseInt(NextValue(), "interval");
                    break;
                case "max-error-rate":
                    options.MaxErrorRate = ParseDouble(NextValue(), "max-error-rate");
                    break;
                case "max-p95-ms":
                    options.MaxP95Ms = ParseDouble(NextValue(), "max-p95-ms");
                    break;
                case "max-p99-ms":
                    options.MaxP99Ms = ParseDouble(NextValue(), "max-p99-ms");
                    break;
                case "min-ops":
                    options.MinOpsPerSecond = ParseDouble(NextValue(), "min-ops");
                    break;
                case "account-prefix":
                    options.AccountPrefix = NextValue();
                    break;
                case "seed":
                    options.Seed = ParseInt(NextValue(), "seed");
                    break;
                case "report":
                    options.ReportPath = NextValue();
                    break;
                case "cleanup-timeout":
                    options.CleanupTimeoutSeconds = ParseInt(NextValue(), "cleanup-timeout");
                    break;
            }
        }

        return options;
    }

    private static int ParseInt(string value, string name)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
        {
            throw new ArgumentException("--" + name + " 需要整数，收到: " + value);
        }

        return result;
    }

    private static double ParseDouble(string value, string name)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
        {
            throw new ArgumentException("--" + name + " 需要数值，收到: " + value);
        }

        return result;
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
@"BotKit CLI - generic multi-bot load test runner

Usage:
  botkit --plugin <path.dll> [--plugin ...] --scenario <name> [options] [--key value ...]

Options:
  --plugin <dll>         加载场景插件程序集（可重复）
  --list                 列出已加载场景
  --scenario <name>      运行指定场景
  --bots <n>             Bot 数量（默认 1）
  --iterations <n>       Iterations 模式每个 Bot 的工作迭代次数（默认 1）
  --duration <seconds>   时长模式：所有 Bot 启动后运行指定的秒数（优先于 iterations）
  --ramp <n>             每秒拉起 Bot 数（默认 0 = 立即全部启动）
  --interval <ms>        两次工作迭代之间的间隔毫秒
  --max-error-rate <r>   错误率上限（0~1）
  --max-p95-ms <ms>      最差步骤 p95 延迟上限
  --max-p99-ms <ms>      最差步骤 p99 延迟上限
  --min-ops <n/s>        最低吞吐（非 think 步骤 / 秒）
  --account-prefix <s>   账号前缀（默认 bot → bot-0001）
  --seed <n>             随机种子
  --cleanup-timeout <s>  清理超时秒数（默认 10）
  --report <path>        输出报告文件（.json 输出 JSON，否则文本）
  --verbose              输出步骤级日志
  --help                 显示帮助

Unknown --key value pairs are forwarded to the plugin as ScenarioArgs.
Built-in scenario: smoke (no plugin needed).
");
    }
}

internal sealed class SmokeScenarioProvider : IBotScenarioProvider
{
    public string Name => "smoke";

    public BotScenario Create(ScenarioArgs args)
    {
        var workDelayMs = args.GetInt("work-ms", 1);
        return new BotScenarioBuilder("smoke")
            .Setup("setup", ctx =>
            {
                ctx.Counter("setup.count");
                return Task.CompletedTask;
            })
            .Step("work", async ctx =>
            {
                await ctx.DelayAsync(workDelayMs);
                ctx.Counter("work.count");
            })
            .Think(0, 2)
            .Cleanup(ctx => { ctx.Counter("cleanup.count"); })
            .Build();
    }
}
