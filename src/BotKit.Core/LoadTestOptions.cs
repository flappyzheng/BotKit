#nullable enable
using System;
using System.Threading;

namespace BotKit
{
    /// <summary>压测/机器人运行参数。</summary>
    public sealed class LoadTestOptions
    {
        /// <summary>Bot 总数。</summary>
        public int Bots { get; set; } = 1;

        /// <summary>非 Duration 模式下每个 Bot 重复执行 Work 的次数（默认 1；无 Work 时忽略）。</summary>
        public int Iterations { get; set; } = 1;

        /// <summary>
        /// 时长模式：大于 TimeSpan.Zero 时 Work 循环执行到窗口结束（窗口从全部 Bot 启动后开始计算）。
        /// 为 0 时按 Iterations 执行。
        /// </summary>
        public TimeSpan Duration { get; set; } = TimeSpan.Zero;

        /// <summary>每秒拉起多少个 Bot；0 或负值表示立即全部启动。</summary>
        public double RampUpPerSecond { get; set; }

        /// <summary>两次 Work 迭代之间的间隔毫秒（默认 0）。</summary>
        public int IterationIntervalMs { get; set; }

        /// <summary>清理阶段最长等待时间，超时后继续收尾。</summary>
        public TimeSpan CleanupTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>每个步骤最多保留的延迟样本数（环形覆盖最旧样本），控制内存占用。</summary>
        public int MaxLatencySamplesPerStep { get; set; } = 100_000;

        /// <summary>报告中最多保留的 Bot 失败样本数。</summary>
        public int MaxErrorSamples { get; set; } = 50;

        /// <summary>允许的步骤错误率上限（0~1，失败尝试数 / 总尝试数），超过则报告不通过。</summary>
        public double? MaxErrorRate { get; set; }

        /// <summary>允许的全局最差 p95 延迟（毫秒），超过则报告不通过。</summary>
        public double? MaxP95Ms { get; set; }

        /// <summary>允许的全局最差 p99 延迟（毫秒），超过则报告不通过。</summary>
        public double? MaxP99Ms { get; set; }

        /// <summary>最低吞吐（非 think 步骤执行次数 / 秒），低于则报告不通过。</summary>
        public double? MinOperationsPerSecond { get; set; }

        /// <summary>账号前缀，默认 bot；BotContext.Account = {prefix}-{index+1:D4}。</summary>
        public string AccountPrefix { get; set; } = "bot";

        /// <summary>Bot 随机种子（Think 抖动等）。</summary>
        public int Seed { get; set; } = 12345;

        /// <summary>Bot 创建后、Setup 之前的回调（注入共享 runtime / session 工厂等）。</summary>
        public Action<BotContext>? OnBotCreated { get; set; }

        /// <summary>可选日志输出（null 表示静默）。</summary>
        public Action<string>? Log { get; set; }

        /// <summary>可选依赖注入容器。</summary>
        public IServiceProvider? Services { get; set; }

        /// <summary>外部取消令牌。</summary>
        public CancellationToken CancellationToken { get; set; }
    }
}
