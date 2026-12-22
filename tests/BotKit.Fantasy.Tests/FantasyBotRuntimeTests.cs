using System;
using System.Threading.Tasks;
using BotKit.Fantasy;
using Xunit;

namespace BotKit.Fantasy.Tests;

/// <summary>
/// Fantasy.Client.Run 是进程级单例：所有测试共享一个 Runtime，且不并行运行。
/// </summary>
public class FantasyBotRuntimeTests
{
    [Fact]
    public async Task RuntimeStartsRunsJobsAndDisposes()
    {
        var runtime = new FantasyBotRuntime(async () =>
        {
            await new global::Fantasy.Generated.BotKit_Fantasy_AssemblyInitializer().Initialize();
        }, "BotKit.Fantasy.Test");
        runtime.Start();

        try
        {
            var value = await runtime.RunAsync(async () =>
            {
                await Task.Delay(1);
                return 42;
            });
            Assert.Equal(42, value);
            Assert.True(runtime.IsStarted);
            Assert.True(FantasyBotRuntime.HasActiveRuntime);

            // 同一进程再启动第二个 Runtime 必须明确拒绝，而不是让 Fantasy 内部报错。
            var second = new FantasyBotRuntime(() => Task.CompletedTask, "BotKit.Fantasy.Test.Second");
            Assert.Throws<InvalidOperationException>(() => second.Start(TimeSpan.FromSeconds(1)));
        }
        finally
        {
            await runtime.DisposeAsync();
        }

        Assert.False(FantasyBotRuntime.HasActiveRuntime);
    }

    [Fact]
    public async Task MultipleBotsShareSingleFantasyRuntime()
    {
        var runtime = new FantasyBotRuntime(async () =>
        {
            await new global::Fantasy.Generated.BotKit_Fantasy_AssemblyInitializer().Initialize();
        }, "BotKit.Fantasy.Test.Shared");
        runtime.Start();

        try
        {
            var scenario = new BotScenarioBuilder("fantasy-adapter")
                .Step("run-on-runtime", async ctx =>
                {
                    var ok = await runtime.RunAsync(async () =>
                    {
                        await Task.Delay(1);
                        return true;
                    });
                    if (!ok) throw new InvalidOperationException("runtime job failed");
                    ctx.Counter("jobs");
                })
                .Build();

            var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 4, Iterations = 3 });
            Assert.True(result.Passed, string.Join(";", result.ThresholdFailures));
            Assert.Equal(4, result.BotsSucceeded);
            Assert.Equal(12, result.Iterations);
        }
        finally
        {
            await runtime.DisposeAsync();
        }
    }
}
