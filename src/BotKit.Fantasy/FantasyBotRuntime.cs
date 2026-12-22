#nullable enable
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace BotKit.Fantasy
{
    /// <summary>
    /// Bot 专用的 Fantasy 客户端运行时：单独线程跑 Fantasy.Client.Run 调度循环。
    /// 所有 Session 操作都必须经 <see cref="RunAsync{T}"/> 投递到该调度上下文执行
    /// （与 Unity 主线程 / 服务端登记线程跑 Client.Run 的约束一致）。
    /// </summary>
    public sealed class FantasyBotRuntime : IAsyncDisposable
    {
        private static int _activeRuntime;

        private readonly ConcurrentQueue<Func<Task>> _queue = new ConcurrentQueue<Func<Task>>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Func<Task> _initialize;
        private readonly string _threadName;
        private Thread? _thread;
        private int _started;

        /// <param name="initialize">协议程序集初始化回调，例如 () => new Xxx_AssemblyInitializer().Initialize()。</param>
        /// <param name="threadName">调度线程名。</param>
        public FantasyBotRuntime(Func<Task> initialize, string threadName = "BotKit.Fantasy.Runtime")
        {
            _initialize = initialize ?? throw new ArgumentNullException(nameof(initialize));
            _threadName = string.IsNullOrWhiteSpace(threadName) ? "BotKit.Fantasy.Runtime" : threadName!;
        }

        public bool IsStarted => Volatile.Read(ref _started) == 1;

        /// <summary>当前进程是否有活跃的 Fantasy 客户端调度运行时。</summary>
        public static bool HasActiveRuntime => Volatile.Read(ref _activeRuntime) != 0;

        public void Start(TimeSpan? readyTimeout = null)
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;

            // Fantasy.Client.Run 是进程级单例：同一进程只允许一个调度循环；多 Bot 共享该 Runtime 投递操作。
            if (Interlocked.CompareExchange(ref _activeRuntime, 1, 0) != 0)
            {
                Volatile.Write(ref _started, 0);
                throw new InvalidOperationException("同一进程只能运行一个 FantasyBotRuntime（Fantasy.Client.Run 为进程级单例），多个 Bot 请共享同一个 Runtime 并通过 RunAsync 投递操作。");
            }

            _thread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = _threadName,
            };
            _thread.Start();

            var timeout = readyTimeout ?? TimeSpan.FromSeconds(15);
            if (!_ready.Task.Wait(timeout))
            {
                throw new TimeoutException("FantasyBotRuntime 未在 " + timeout.TotalSeconds + "s 内就绪");
            }

            try
            {
                _ready.Task.GetAwaiter().GetResult();
            }
            catch
            {
                Interlocked.Exchange(ref _activeRuntime, 0);
                throw;
            }
        }

        private void RunLoop()
        {
            try
            {
                global::Fantasy.Client.Run(async () =>
                {
                    try
                    {
                        await _initialize().ConfigureAwait(false);
                        _ready.TrySetResult(true);

                        while (!_cts.IsCancellationRequested)
                        {
                            while (_queue.TryDequeue(out var job))
                            {
                                await job().ConfigureAwait(false);
                            }

                            await Task.Delay(5).ConfigureAwait(false);
                        }
                    }
                    catch (Exception e)
                    {
                        _ready.TrySetException(e);
                        Console.Error.WriteLine("[BotKit.Fantasy] runtime 异常：" + e);
                    }
                    finally
                    {
                        while (_queue.TryDequeue(out var pending))
                        {
                            await pending().ConfigureAwait(false);
                        }
                    }
                });
            }
            catch (Exception e)
            {
                _ready.TrySetException(e);
                Console.Error.WriteLine("[BotKit.Fantasy] Client.Run 退出异常：" + e);
            }
            finally
            {
                _stopped.TrySetResult(true);
            }
        }

        /// <summary>把一段使用 Fantasy Session 的操作投递到客户端调度线程执行。</summary>
        public Task<T> RunAsync<T>(Func<Task<T>> action)
        {
            if (_cts.IsCancellationRequested)
            {
                throw new ObjectDisposedException(nameof(FantasyBotRuntime));
            }

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Enqueue(async () =>
            {
                try
                {
                    tcs.TrySetResult(await action().ConfigureAwait(false));
                }
                catch (Exception e)
                {
                    tcs.TrySetException(e);
                }
            });
            return tcs.Task;
        }

        public Task RunAsync(Func<Task> action)
        {
            return RunAsync<bool>(async () =>
            {
                await action().ConfigureAwait(false);
                return true;
            });
        }

        public async ValueTask DisposeAsync()
        {
            var previous = Interlocked.Exchange(ref _started, 2);
            if (previous == 0 || previous == 2)
            {
                if (previous == 0) Interlocked.Exchange(ref _activeRuntime, 0);
                return;
            }

            _cts.Cancel();

            try
            {
                await _stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // 客户端线程未在超时内退出：进程退出时后台线程会被回收；不阻塞测试收尾
            }

            Interlocked.Exchange(ref _activeRuntime, 0);
            _cts.Dispose();
        }
    }
}
