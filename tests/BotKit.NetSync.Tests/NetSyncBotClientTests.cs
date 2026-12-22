using System;
using System.Threading.Tasks;
using BotKit.NetSync;
using NetSync;
using Xunit;

namespace BotKit.NetSync.Tests;

public class NetSyncBotClientTests
{
    [Fact]
    public async Task LocalClientStartsInvokesOnDriverThreadAndDisposes()
    {
        var client = new NetSyncBotClient(new NetSyncBotOptions { Role = NetSyncBotRole.Local, LoopIntervalMs = 1 });
        await client.StartAsync();

        var mode = await client.InvokeAsync(world => world.Mode);
        Assert.Equal(NetWorldMode.Host, mode);
        Assert.True(client.IsReady);

        var ticks = 0;
        var ok = await client.WaitUntilAsync(world =>
        {
            ticks++;
            return ticks >= 3;
        }, TimeSpan.FromSeconds(2));
        Assert.True(ok);
        Assert.True(ticks >= 3);

        await client.DisposeAsync();
        Assert.True(true);
    }

    [Fact]
    public async Task ScenarioWithNetSyncClientRunsAndCleansUp()
    {
        var scenario = new BotScenarioBuilder("netsync-local")
            .Setup("start", async ctx =>
            {
                var client = new NetSyncBotClient(new NetSyncBotOptions { Role = NetSyncBotRole.Local, LoopIntervalMs = 1 });
                await client.StartAsync(ctx.CancellationToken);
                ctx.Set("client", client);
                ctx.RegisterDisposable(client);
                ctx.Counter("connected");
            })
            .Step("tick", async ctx =>
            {
                var client = ctx.Get<NetSyncBotClient>("client")!;
                var ready = await client.InvokeAsync(world => world.IsClientReady);
                Assert.True(ready);
                ctx.Counter("tick");
            })
            .Think(0, 1)
            .Build();

        var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions
        {
            Bots = 2,
            Iterations = 5,
        });

        Assert.True(result.Passed, string.Join(";", result.ThresholdFailures));
        Assert.Equal(2, result.BotsSucceeded);
        Assert.Equal(10, result.Counters["tick"]);
    }

    [Fact]
    public async Task DisposeIsIdempotentWithoutStart()
    {
        var client = new NetSyncBotClient();
        await client.DisposeAsync();
        await client.DisposeAsync();
    }
}
