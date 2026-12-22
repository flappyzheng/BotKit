#nullable enable
using BotKit;

namespace BotKit.SamplePlugin;

/// <summary>
/// 示例场景：
///   --work-ms 10      每个工作步骤的模拟耗时
///   --fail-ms 0       工作步骤失败前的耗时（0 表示不失败）
///   --setup-ms 5      Setup 模拟耗时
/// </summary>
public sealed class SampleScenarioProvider : IBotScenarioProvider
{
    public string Name => "sample";

    public BotScenario Create(ScenarioArgs args)
    {
        var setupMs = args.GetInt("setup-ms", 5);
        var workMs = args.GetInt("work-ms", 10);
        var failMs = args.GetInt("fail-ms", 0);

        return new BotScenarioBuilder("sample")
            .Setup("connect", async ctx =>
            {
                await ctx.DelayAsync(setupMs);
                ctx.Set("connected", true);
                ctx.Counter("sample.connected");
            }, maxAttempts: 2, retryDelayMs: 10)
            .Step("work", async ctx =>
            {
                await ctx.DelayAsync(workMs);
                if (failMs > 0 && ctx.Random.Next(100) == 0)
                {
                    throw new InvalidOperationException("sample simulated failure");
                }

                ctx.Counter("sample.work");
            }, timeoutMs: 5000)
            .Think(0, 5)
            .Cleanup(ctx =>
            {
                if (ctx.Get<bool>("connected"))
                {
                    ctx.Counter("sample.disconnected");
                }
            })
            .Build();
    }
}
