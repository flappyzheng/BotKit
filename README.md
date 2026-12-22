# BotKit

通用、可复用的多 Bot 压测 / 场景化机器人框架，面向 .NET（Core 为 `netstandard2.1` + C# 9）。
不绑定任何具体业务协议或服务端：Bot 场景以插件形式编写，既可作为库嵌入测试项目，也可通过 CLI 加载插件直接压测。

当前仓库内置两类适配层：

- **BotKit.Fantasy**：`Fantasy-Next` 客户端适配（独立调度线程跑 `Fantasy.Client.Run`）
- **BotKit.NetSync**：`NetSync` 适配（自带驱动线程的 `NetWorld` 客户端，支持 Client / Local / Host）

## 特性

- **场景模型**：`OnStart`（整轮压测开始一次）→ `Setup`（每 Bot 一次）→ `Work`（按 `Iterations` 或 `Duration` 循环）→ `Cleanup`（每 Bot 必定执行，支持超时）→ `OnFinish`（整轮结束一次）
- **步骤能力**：单步超时、重试与重试计数、随机 `Think` 等待、`Cleanup` 栈（`RegisterCleanup` / `RegisterDisposable`）
- **负载模型**：Bot 数量、每秒 Ramp-up、迭代间隔、固定时长窗口（从全部 Bot 拉起后开始计时）
- **指标**：每步骤 attempts / succeeded / failed / retries、avg / p50 / p90 / p95 / p99 / max 延迟、自定义 Counter
- **阈值判定**：`MaxErrorRate`、`MaxP95Ms`、`MaxP99Ms`、`MinOperationsPerSecond`，失败时 CLI 返回非 0
- **报告**：控制台文本报告 + 结构化 JSON（`--report out.json`）
- **CLI 插件加载**：`--plugin xxx.dll --list/--scenario`，未识别参数自动作为 `ScenarioArgs` 透传给场景
- **零第三方依赖**：Core / NetSync 适配层仅用 BCL；只有 Fantasy 适配层依赖 `Fantasy-Next.DotNet`

## 仓库结构

```
BotKit/
├─ src/
│  ├─ BotKit.Core/        场景模型 / Runner / 指标 / 报告（netstandard2.1，无外部依赖）
│  ├─ BotKit.Fantasy/     Fantasy-Next 客户端适配（net10.0，Fantasy-Next.DotNet 1.0.5）
│  ├─ BotKit.NetSync/     NetSync 适配（netstandard2.1，引用 NetSync Core）
│  └─ BotKit.Cli/         CLI 入口（net10.0，插件加载 + 报告输出）
├─ samples/
│  └─ BotKit.SamplePlugin/ 示例插件场景
├─ tests/
│  ├─ BotKit.Core.Tests/
│  ├─ BotKit.Fantasy.Tests/
│  └─ BotKit.NetSync.Tests/
├─ BotKit.slnx
└─ README.md
```

`BotKit.NetSync` 默认引用仓库同级的 `../NetSync/Server~/NetSync.Core.csproj`。
单独克隆仓库时请把 `NetSync` 放在同级目录，或通过 `-p:NetSyncRoot=/path/to/NetSync/` 指定：

```bash
git clone https://github.com/flappyzheng/BotKit.git
git clone https://github.com/flappyzheng/Net-Sync.git NetSync
```

## 快速开始

需要 .NET SDK（net10.0 用于 CLI / Fantasy / 测试；`BotKit.Core` 与 `BotKit.NetSync` 目标 `netstandard2.1`）。

```bash
dotnet build BotKit.slnx -c Release
dotnet test  BotKit.slnx -c Release --no-build

# 内置 smoke 场景（无需插件）
dotnet run --project src/BotKit.Cli -c Release -- \
  --scenario smoke --bots 4 --iterations 10 --max-p95-ms 500 --report out/smoke.json

# 加载示例插件
dotnet build samples/BotKit.SamplePlugin -c Release
dotnet run --project src/BotKit.Cli -c Release --no-build -- \
  --plugin samples/BotKit.SamplePlugin/bin/Release/net10.0/BotKit.SamplePlugin.dll \
  --list
dotnet run --project src/BotKit.Cli -c Release --no-build -- \
  --plugin samples/BotKit.SamplePlugin/bin/Release/net10.0/BotKit.SamplePlugin.dll \
  --scenario sample --bots 4 --duration 5 --ramp 20 --work-ms 20 \
  --max-error-rate 0.01 --max-p99-ms 200 --report out/sample.json
```

CLI 退出码：`0` 通过；`1` 任意 Bot 失败 / 阈值未通过 / 被取消；`2` 参数或插件错误。

## 编写场景插件

场景通过 `IBotScenarioProvider` 暴露给 CLI，插件程序集需引用 `BotKit.Core`（推荐 `Private="false"`，由宿主提供）：

```csharp
using BotKit;

public sealed class MyScenarioProvider : IBotScenarioProvider
{
    public string Name => "my-scenario";

    public BotScenario Create(ScenarioArgs args)
    {
        var gateUrl = args.Get("gate", "ws://127.0.0.1:20000");
        var thinkMin = args.GetInt("think-min", 50);
        var thinkMax = args.GetInt("think-max", 200);

        return new BotScenarioBuilder("my-scenario")
            .Setup("connect", async ctx =>
            {
                var conn = await ConnectAsync(gateUrl, ctx.Account, ctx.CancellationToken);
                ctx.Set("conn", conn);
                ctx.RegisterDisposable(conn);       // 逆序清理
            }, maxAttempts: 3, retryDelayMs: 200, timeoutMs: 5000)
            .Step("send-action", async ctx =>
            {
                var conn = ctx.Get<MyConnection>("conn")!;
                await conn.SendAsync("some-command", ctx.CancellationToken);
                ctx.Counter("action.sent");
            }, timeoutMs: 3000)
            .Think(thinkMin, thinkMax)
            .Cleanup(ctx => { /* 额外清理逻辑（可选） */ })
            .Build();
    }
}
```

CLI 调用：

```bash
botkit --plugin MyPlugin.dll --scenario my-scenario \
  --bots 10 --duration 30 --ramp 5 --gate ws://127.0.0.1:20000 --think-min 100
```

`--gate` / `--think-min` 等未知参数会进入 `ScenarioArgs`；内置选项（`--bots`、`--duration`、`--iterations`、`--ramp`、`--interval`、阈值、`--report`、`--account-prefix`、`--seed`、`--cleanup-timeout`、`--verbose`）由 Runner 消费。

## 作为库使用

```csharp
var scenario = new BotScenarioBuilder("demo")
    .Setup("setup", ctx => Task.CompletedTask)
    .Step("work", async ctx => await Task.Delay(1, ctx.CancellationToken))
    .Build();

var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions
{
    Bots = 8,
    Duration = TimeSpan.FromSeconds(10),
    RampUpPerSecond = 4,
    MaxErrorRate = 0.01,
    MaxP95Ms = 200,
    OnBotCreated = ctx => { /* 注入共享资源 */ },
});

ConsoleReportWriter.Write(result);
string json = JsonReportWriter.ToJson(result);
```

`LoadTestOptions.Iterations` 模式与 `Duration` 模式二选一：`Duration > 0` 时 Work 循环到窗口结束；否则每个 Bot 执行 `Iterations` 次。
`Duration` 窗口从全部 Bot 拉起（包含 Ramp-up）后开始计时。
`OnStart()` / `OnFinish()` 是整轮级别的生命周期钩子（所有 Bot 共享一次），适合启动/释放进程级资源（如 `FantasyBotRuntime`）；`OnFinish` 在 `OnStart` 抛异常或外部取消时也会执行。
`OnBotCreated` 在每个 Bot 创建后、Setup 之前调用，适合写入共享工厂或会话信息到 `ctx.Items`。
`result.Passed` 在未取消、`BotsFailed == 0` 且所有阈值满足时为 `true`；重试后最终成功的步骤不算 Bot 失败，但会计入 `ErrorsTotal` 与 `ErrorRate`。

## Fantasy 适配（BotKit.Fantasy）

`Fantasy.Client.Run` 是进程级单例：**同一进程只允许一个活跃的 `FantasyBotRuntime`**，多 Bot 共享同一个 Runtime，
所有 Session 操作通过 `Runtime.RunAsync(...)` 投递到该调度线程串行执行（与 Unity 主线程约束一致）。

```csharp
using BotKit.Fantasy;

// 进程启动时创建一次；initialize 传入你的协议程序集初始化器
var runtime = new FantasyBotRuntime(
    () => new global::Fantasy.Generated.Your_AssemblyInitializer().Initialize());
runtime.Start();

try
{
    var scenario = new BotScenarioBuilder("fantasy-login")
        .Setup("login", async ctx =>
        {
            // 在 Fantasy 调度线程上执行登录/进厅
            var session = await runtime.RunAsync(() => LoginAsync(ctx.Account));
            ctx.Set("session", session);
            ctx.RegisterCleanup(() => runtime.RunAsync(() => session.DisposeAsync().AsTask()));
        }, maxAttempts: 3, retryDelayMs: 500, timeoutMs: 10000)
        .Step("lobby-command", async ctx =>
        {
            var session = ctx.Get<Fantasy.Session>("session")!;
            await runtime.RunAsync(() => SendLobbyCommandAsync(session, ctx.CancellationToken));
        }, timeoutMs: 5000)
        .Think(50, 150)
        .Build();

    var result = await new BotRunner().RunAsync(scenario, new LoadTestOptions { Bots = 10, Iterations = 5 });
    ConsoleReportWriter.Write(result);
}
finally
{
    await runtime.DisposeAsync();
}
```

说明：

- 第二个 `Start()` 在已有活跃 Runtime 时抛出 `InvalidOperationException`，避免 `Fantasy.Client.Run` 内部冲突。
- 每个 Bot 独立 Session；共享 Runtime 只串行化调度上下文投递，不等于单连接。
- 本仓库不包含任何业务协议；业务插件把生成的 `OuterMessage` / `OuterOpcode` / 初始化器编进插件即可。

## NetSync 适配（BotKit.NetSync）

`NetSyncBotClient` 自带驱动线程循环执行 `transport.Poll()` + `world.Tick(dt)`，
所有 `NetWorld` 访问通过 `InvokeAsync` / `SendCommandAsync` / `WaitUntilAsync` 投递到驱动线程串行执行。

```csharp
using BotKit.NetSync;

var scenario = new BotScenarioBuilder("netsync-client")
    .Setup("connect", async ctx =>
    {
        var client = new NetSyncBotClient(new NetSyncBotOptions
        {
            Role = NetSyncBotRole.Client,
            Host = args.Get("host", "127.0.0.1"),
            Port = args.GetInt("port", 28800),
            NetId = 1,
            BehavioursFactory = () => new object[] { new MyNetworkBehaviour() },
            PrefabSpawnHandler = (netId, prefabKey) => new object[] { /* 创建对应组件 */ },
            // ConfigureWorld 可设置 TcpNetTransport 的 Token / HandshakeTokenValidator 等
        });
        await client.StartAsync(ctx.CancellationToken); // Client 模式等待连接就绪
        ctx.Set("client", client);
        ctx.RegisterDisposable(client);
    }, timeoutMs: 10000)
    .Step("send-command", async ctx =>
    {
        var client = ctx.Get<NetSyncBotClient>("client")!;
        var target = await client.InvokeAsync(world => world); // 获取用于发送 Command 的目标对象
        await client.SendCommandAsync(target, "DoAction", (object?)ctx.BotIndex);
        await client.WaitUntilAsync(
            world => /* 断言同步状态已到达 */ true,
            TimeSpan.FromSeconds(2), ctx.CancellationToken);
    }, timeoutMs: 5000)
    .Build();
```

- `Role = Local` 使用 `NetWorld.StartLocal()`（单机，无传输层）；`Role = Host` 用 `StartHost` 监听端口，适合同进程拉起 Host + 多个 Client Bot 做真实回环压测。
- `TransportFactory` 默认 `TcpNetTransport`；如需 KCP / WebSocket / 自定义传输，传入工厂即可（`ConfigureWorld(world, transport)` 可设置握手令牌等）。
- 适配层不引用 UnityEngine，可用于纯 .NET 压测进程。

## CLI 选项

| 选项 | 说明 |
|---|---|
| `--plugin <dll>` | 加载场景插件（可重复） |
| `--list` | 列出已加载场景 |
| `--scenario <name>` | 运行指定场景 |
| `--bots <n>` | Bot 数量（默认 1） |
| `--iterations <n>` | Iterations 模式每个 Bot 的 Work 迭代次数（默认 1） |
| `--duration <seconds>` | 时长模式（优先于 iterations） |
| `--ramp <n>` | 每秒拉起 Bot 数（默认 0 = 立即全部启动） |
| `--interval <ms>` | Work 迭代间隔毫秒 |
| `--max-error-rate <r>` | 错误率上限（0~1） |
| `--max-p95-ms <ms>` / `--max-p99-ms <ms>` | 最差步骤 p95 / p99 上限 |
| `--min-ops <n/s>` | 最低吞吐（非 think 步骤 / 秒） |
| `--account-prefix <s>` | 账号前缀，默认 `bot` → `bot-0001` |
| `--seed <n>` | 随机种子（Think 抖动可复现） |
| `--cleanup-timeout <s>` | Cleanup 最长等待秒数（默认 10） |
| `--report <path>` | 输出报告；`.json` 结尾写 JSON，否则文本 |
| `--verbose` | 输出步骤失败日志 |
| `--help` | 帮助 |
| `--key value` | 其他未知参数原样透传为 `ScenarioArgs` |

## 验证命令

```bash
dotnet build BotKit.slnx -c Release -v q
dotnet test  BotKit.slnx -c Release --no-build -v q
```

## License

MIT © 2026 flappyzheng
