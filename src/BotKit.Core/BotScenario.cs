#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BotKit
{
    /// <summary>Bot 场景中的一个步骤。</summary>
    public sealed class BotStep
    {
        public BotStep(string name, Func<BotContext, Task> execute, int maxAttempts = 1, int retryDelayMs = 0, int timeoutMs = 0, bool recordMetrics = true, bool isThink = false)
        {
            Name = string.IsNullOrWhiteSpace(name) ? "step" : name!;
            Execute = execute ?? throw new ArgumentNullException(nameof(execute));
            MaxAttempts = maxAttempts < 1 ? 1 : maxAttempts;
            RetryDelayMs = retryDelayMs < 0 ? 0 : retryDelayMs;
            TimeoutMs = timeoutMs < 0 ? 0 : timeoutMs;
            RecordMetrics = recordMetrics;
            IsThink = isThink;
        }

        public string Name { get; }

        public Func<BotContext, Task> Execute { get; }

        public int MaxAttempts { get; }

        public int RetryDelayMs { get; }

        /// <summary>单次尝试超时毫秒；0 表示不单独限时（仅受全局取消影响）。</summary>
        public int TimeoutMs { get; }

        public bool RecordMetrics { get; }

        public bool IsThink { get; }
    }

    /// <summary>
    /// 可复用的 Bot 场景定义：Setup 每个 Bot 只跑一次；Work 按迭代/时长循环执行；Cleanup 必定执行。
    /// </summary>
    public sealed class BotScenario
    {
        public BotScenario(string name, IReadOnlyList<BotStep> setup, IReadOnlyList<BotStep> work, Func<BotContext, Task>? cleanup, Func<Task>? onStart = null, Func<Task>? onFinish = null)
        {
            Name = string.IsNullOrWhiteSpace(name) ? "default" : name!;
            Setup = setup ?? Array.Empty<BotStep>();
            Work = work ?? Array.Empty<BotStep>();
            Cleanup = cleanup;
            OnStart = onStart;
            OnFinish = onFinish;
        }

        public string Name { get; }

        /// <summary>每次 RunAsync 启动 Bot 之前执行一次（适合启动进程级共享资源，如 Fantasy Runtime）。</summary>
        public Func<Task>? OnStart { get; }

        /// <summary>所有 Bot 收尾后执行一次（无论成功/失败/取消，适合释放 OnStart 创建的资源）。</summary>
        public Func<Task>? OnFinish { get; }

        /// <summary>每个 Bot 只执行一次（登录、连接、进厅等）。</summary>
        public IReadOnlyList<BotStep> Setup { get; }

        /// <summary>按 Iterations / Duration 重复执行的工作步骤（命令、心跳、对局操作等）。</summary>
        public IReadOnlyList<BotStep> Work { get; }

        public Func<BotContext, Task>? Cleanup { get; }

        public bool HasWork => Work.Count > 0;
    }

    /// <summary>场景构建器（流式声明 Setup / Step / Think / Cleanup）。</summary>
    public sealed class BotScenarioBuilder
    {
        private readonly string _name;
        private readonly List<BotStep> _setup = new List<BotStep>();
        private readonly List<BotStep> _work = new List<BotStep>();
        private Func<BotContext, Task>? _cleanup;
        private Func<Task>? _onStart;
        private Func<Task>? _onFinish;

        public BotScenarioBuilder(string name)
        {
            _name = string.IsNullOrWhiteSpace(name) ? "default" : name!;
        }

        /// <summary>每个 Bot 只执行一次的前置步骤（连接/登录/进厅）。</summary>
        public BotScenarioBuilder Setup(string name, Func<BotContext, Task> execute, int maxAttempts = 1, int retryDelayMs = 0, int timeoutMs = 0)
        {
            _setup.Add(new BotStep(name, execute, maxAttempts, retryDelayMs, timeoutMs));
            return this;
        }

        /// <summary>工作步骤：Iterations 模式下执行 Iterations 次；Duration 模式下循环到窗口结束。</summary>
        public BotScenarioBuilder Step(string name, Func<BotContext, Task> execute, int maxAttempts = 1, int retryDelayMs = 0, int timeoutMs = 0)
        {
            _work.Add(new BotStep(name, execute, maxAttempts, retryDelayMs, timeoutMs));
            return this;
        }

        /// <summary>在工作步骤之间加入随机等待（不计入步骤延迟指标）。</summary>
        public BotScenarioBuilder Think(int minMs, int maxMs)
        {
            var min = minMs < 0 ? 0 : minMs;
            var max = maxMs < min ? min : maxMs;
            _work.Add(new BotStep("think", ctx => ctx.DelayAsync(min, max), recordMetrics: false, isThink: true));
            return this;
        }

        /// <summary>清理回调：无论成功/失败/取消都会执行，适合关闭连接、释放资源。</summary>
        public BotScenarioBuilder Cleanup(Func<BotContext, Task> cleanup)
        {
            _cleanup = cleanup;
            return this;
        }

        /// <summary>清理回调（同步）。</summary>
        public BotScenarioBuilder Cleanup(Action cleanup)
        {
            if (cleanup != null)
            {
                _cleanup = _ =>
                {
                    cleanup();
                    return Task.CompletedTask;
                };
            }

            return this;
        }

        /// <summary>清理回调（同步，可读取 BotContext）。</summary>
        public BotScenarioBuilder Cleanup(Action<BotContext> cleanup)
        {
            if (cleanup != null)
            {
                _cleanup = ctx =>
                {
                    cleanup(ctx);
                    return Task.CompletedTask;
                };
            }

            return this;
        }

        /// <summary>整轮压测开始前执行一次（启动进程级共享资源）。</summary>
        public BotScenarioBuilder OnStart(Func<Task> onStart)
        {
            _onStart = onStart;
            return this;
        }

        public BotScenarioBuilder OnStart(Action onStart)
        {
            if (onStart != null)
            {
                _onStart = () =>
                {
                    onStart();
                    return Task.CompletedTask;
                };
            }

            return this;
        }

        /// <summary>整轮压测结束后执行一次（无论成功/失败/取消，释放 OnStart 创建的资源）。</summary>
        public BotScenarioBuilder OnFinish(Func<Task> onFinish)
        {
            _onFinish = onFinish;
            return this;
        }

        public BotScenarioBuilder OnFinish(Action onFinish)
        {
            if (onFinish != null)
            {
                _onFinish = () =>
                {
                    onFinish();
                    return Task.CompletedTask;
                };
            }

            return this;
        }

        public BotScenario Build()
        {
            return new BotScenario(_name, _setup.ToArray(), _work.ToArray(), _cleanup, _onStart, _onFinish);
        }
    }

    /// <summary>
    /// 场景插件入口：CLI --plugin 加载程序集后，通过该接口发现可运行场景。
    /// </summary>
    public interface IBotScenarioProvider
    {
        /// <summary>场景名（CLI --scenario 使用）。</summary>
        string Name { get; }

        /// <summary>用命令行参数创建场景（可读取 gate/addr/cmd 等自定义参数）。</summary>
        BotScenario Create(ScenarioArgs args);
    }
}
