#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BotKit
{
    /// <summary>
    /// 单个 Bot 的运行上下文：账号/序号/状态包/取消令牌/清理栈/指标入口。
    /// 每个 Bot 的步骤串行执行，Items 与清理栈不需要加锁。
    /// </summary>
    public sealed class BotContext
    {
        private readonly Dictionary<string, object?> _items = new Dictionary<string, object?>(StringComparer.Ordinal);
        private readonly List<Func<BotContext, Task>> _cleanups = new List<Func<BotContext, Task>>();

        public BotContext(int botIndex, string botId, string account, IServiceProvider? services, Random random, CancellationToken cancellationToken, LoadMetrics metrics)
        {
            BotIndex = botIndex;
            BotId = botId;
            Account = account;
            Services = services;
            Random = random;
            CancellationToken = cancellationToken;
            Metrics = metrics;
        }

        /// <summary>从 0 开始的 Bot 序号。</summary>
        public int BotIndex { get; }

        /// <summary>形如 bot-0001 的稳定标识。</summary>
        public string BotId { get; }

        /// <summary>默认 {AccountPrefix}-{index+1:D4}（如 bot-0001）。</summary>
        public string Account { get; }

        public IServiceProvider? Services { get; }

        public Random Random { get; }

        /// <summary>当前步骤的取消令牌（步骤超时/外部取消/到达 duration 时触发）。</summary>
        public CancellationToken CancellationToken { get; internal set; }

        public LoadMetrics Metrics { get; }

        /// <summary>当前迭代号（首次进入 Work 步骤为 1；Setup 阶段为 0）。</summary>
        public long Iteration { get; internal set; }

        public IReadOnlyDictionary<string, object?> Items => _items;

        public void Set(string key, object? value)
        {
            _items[key] = value;
        }

        public T? Get<T>(string key)
        {
            return _items.TryGetValue(key, out var value) && value is T typed ? typed : default;
        }

        public bool TryGet<T>(string key, out T? value)
        {
            if (_items.TryGetValue(key, out var raw) && raw is T typed)
            {
                value = typed;
                return true;
            }

            value = default;
            return false;
        }

        /// <summary>注册逆序清理回调（无论 Bot 成功/失败/取消都会执行）。</summary>
        public void RegisterCleanup(Func<BotContext, Task> cleanup)
        {
            if (cleanup != null) _cleanups.Add(cleanup);
        }

        public void RegisterCleanup(Func<Task> cleanup)
        {
            if (cleanup != null) _cleanups.Add(_ => cleanup());
        }

        public void RegisterCleanup(Action cleanup)
        {
            if (cleanup != null)
            {
                _cleanups.Add(_ =>
                {
                    cleanup();
                    return Task.CompletedTask;
                });
            }
        }

        public void RegisterDisposable(IAsyncDisposable disposable)
        {
            if (disposable != null) _cleanups.Add(_ => disposable.DisposeAsync().AsTask());
        }

        public void RegisterDisposable(IDisposable disposable)
        {
            if (disposable != null)
            {
                _cleanups.Add(_ =>
                {
                    disposable.Dispose();
                    return Task.CompletedTask;
                });
            }
        }

        /// <summary>按注册逆序执行清理并清空清理栈。</summary>
        internal async Task RunCleanupsAsync()
        {
            for (var i = _cleanups.Count - 1; i >= 0; i--)
            {
                await _cleanups[i](this);
            }

            _cleanups.Clear();
        }

        public Task DelayAsync(int milliseconds)
        {
            return milliseconds <= 0 ? Task.CompletedTask : Task.Delay(milliseconds, CancellationToken);
        }

        public Task DelayAsync(int minMilliseconds, int maxMilliseconds)
        {
            if (maxMilliseconds < minMilliseconds) maxMilliseconds = minMilliseconds;
            var delay = minMilliseconds == maxMilliseconds
                ? minMilliseconds
                : Random.Next(minMilliseconds, maxMilliseconds + 1);
            return DelayAsync(delay);
        }

        /// <summary>自定义业务计数器（如补丁数量、命中的业务错误码等）。</summary>
        public void Counter(string name, long delta = 1)
        {
            Metrics.IncrementCounter(name, delta);
        }
    }
}
