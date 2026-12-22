#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace BotKit.Fantasy
{
    /// <summary>
    /// 共享同一个 <see cref="FantasyBotRuntime"/> 的 Bot 辅助基类：
    /// 构造函数中绑定 Runtime 并写到 <see cref="BotContext.Items"/>，Cleanup 时释放 Session。
    /// 具体协议操作仍由使用方通过 Runtime.RunAsync 执行（BotKit 不绑定任何业务协议）。
    /// </summary>
    public abstract class FantasyBotBase : IAsyncDisposable
    {
        protected FantasyBotBase(BotContext context, FantasyBotRuntime runtime)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            Runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        }

        public BotContext Context { get; }

        public FantasyBotRuntime Runtime { get; }

        /// <summary>在调度线程上执行协议操作。</summary>
        protected Task<T> RunAsync<T>(Func<Task<T>> action)
        {
            return Runtime.RunAsync(action);
        }

        protected Task RunAsync(Func<Task> action)
        {
            return Runtime.RunAsync(action);
        }

        public abstract ValueTask DisposeAsync();
    }

    /// <summary>可选：把 Bot 连接/断开流程包装成可注册的清理资源。</summary>
    public sealed class FantasyBotLifetime : IAsyncDisposable
    {
        private readonly Func<ValueTask> _dispose;
        private int _disposed;

        public FantasyBotLifetime(Func<ValueTask> dispose)
        {
            _dispose = dispose ?? throw new ArgumentNullException(nameof(dispose));
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            await _dispose().ConfigureAwait(false);
        }
    }
}
