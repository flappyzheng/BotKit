#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NetSync;

namespace BotKit.NetSync
{
    /// <summary>
    /// 自带驱动线程的 NetSync Bot 客户端：
    /// 驱动线程负责 transport.Poll() + world.Tick(dt)，所有 World 访问通过 <see cref="InvokeAsync{T}(Func{NetWorld, T})"/>
    /// 投递到驱动线程串行执行，避免多线程同时改状态。
    /// </summary>
    public sealed class NetSyncBotClient : IAsyncDisposable
    {
        private readonly NetSyncBotOptions _options;
        private readonly ConcurrentQueue<Action> _jobs = new ConcurrentQueue<Action>();
        private readonly object _startGate = new object();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private NetWorld? _world;
        private INetTransport? _transport;
        private Thread? _thread;
        private int _started;
        private int _disposed;

        public NetSyncBotClient(NetSyncBotOptions? options = null)
        {
            _options = options ?? new NetSyncBotOptions();
        }

        public NetWorld World => _world ?? throw new InvalidOperationException("NetSyncBotClient 尚未启动或已释放");

        public INetTransport? Transport => _transport;

        public bool IsReady => _world != null && _world.Mode != NetWorldMode.None && (_world.Mode != NetWorldMode.Client || _world.IsClientReady);

        /// <summary>启动连接并等待就绪（Client 模式等待 IsClientReady）。</summary>
        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("NetSyncBotClient 已启动");

            var world = new NetWorld();
            INetTransport? transport = null;
            if (_options.Role == NetSyncBotRole.Local)
            {
                _options.ConfigureWorld?.Invoke(world, null);
                world.StartLocal();
            }
            else
            {
                transport = (_options.TransportFactory ?? (() => new TcpNetTransport()))();
                _options.ConfigureWorld?.Invoke(world, transport);
                if (_options.Role == NetSyncBotRole.Host)
                {
                    world.StartHost(transport, _options.Port);
                }
                else
                {
                    world.StartClient(transport, _options.Host, _options.Port);
                }
            }

            if (_options.PrefabSpawnHandler != null) world.PrefabSpawnHandler = _options.PrefabSpawnHandler;
            if (_options.NetId != 0 && _options.BehavioursFactory != null)
            {
                world.RegisterSceneObject(_options.NetId, _options.BehavioursFactory());
            }

            _world = world;
            _transport = transport;

            _thread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "BotKit.NetSync.Client",
            };
            _thread.Start();

            if (_options.Role == NetSyncBotRole.Client)
            {
                try
                {
                    await WaitUntilAsync(w => w.IsClientReady, TimeSpan.FromMilliseconds(_options.ReadyTimeoutMs), cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    await DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }
        }

        private void RunLoop()
        {
            var stopwatch = Stopwatch.StartNew();
            var lastMs = stopwatch.Elapsed.TotalMilliseconds;
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    while (_jobs.TryDequeue(out var job))
                    {
                        job();
                    }

                    var world = _world;
                    var transport = _transport;
                    try
                    {
                        transport?.Poll();
                        var nowMs = stopwatch.Elapsed.TotalMilliseconds;
                        var deltaSeconds = _options.FixedDeltaSeconds > 0
                            ? _options.FixedDeltaSeconds
                            : Math.Min(0.25, Math.Max(0, (nowMs - lastMs) / 1000.0));
                        lastMs = nowMs;
                        world?.Tick(deltaSeconds);
                    }
                    catch (Exception ex)
                    {
                        NetLog.Warning("BotKit.NetSync loop error: " + ex.Message);
                    }

                    _ready.TrySetResult(true);
                    Thread.Sleep(_options.LoopIntervalMs < 1 ? 1 : _options.LoopIntervalMs);
                }
            }
            finally
            {
                while (_jobs.TryDequeue(out var pending))
                {
                    pending();
                }

                _stopped.TrySetResult(true);
            }
        }

        /// <summary>在驱动线程上执行一段 World 操作。</summary>
        public Task<T> InvokeAsync<T>(Func<NetWorld, T> action)
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(NetSyncBotClient));
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _jobs.Enqueue(() =>
            {
                try
                {
                    tcs.TrySetResult(action(_world!));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        public Task InvokeAsync(Action<NetWorld> action)
        {
            return InvokeAsync<bool>(world =>
            {
                action(world);
                return true;
            });
        }

        /// <summary>在驱动线程上发送 Command RPC。</summary>
        public Task SendCommandAsync(object target, string methodName, params object?[] args)
        {
            return InvokeAsync(world => world.SendCommand(target, methodName, args));
        }

        /// <summary>等待驱动线程上的条件成立（每轮驱动循环检查一次）。</summary>
        public async Task<bool> WaitUntilAsync(Func<NetWorld, bool> condition, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            if (condition == null) throw new ArgumentNullException(nameof(condition));
            var started = Stopwatch.StartNew();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var satisfied = await InvokeAsync(condition).ConfigureAwait(false);
                if (satisfied) return true;
                if (timeout > TimeSpan.Zero && started.Elapsed >= timeout)
                {
                    throw new TimeoutException("NetSyncBotClient 等待条件超时（" + timeout.TotalMilliseconds + "ms）");
                }

                await Task.Delay(_options.LoopIntervalMs < 1 ? 1 : _options.LoopIntervalMs, cancellationToken).ConfigureAwait(false);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            _cts.Cancel();
            if (Volatile.Read(ref _started) == 0)
            {
                _cts.Dispose();
                return;
            }

            try
            {
                await Task.WhenAny(_stopped.Task, Task.Delay(5000)).ConfigureAwait(false);
            }
            catch
            {
                // ignore
            }

            try { _world?.Stop(); } catch { }
            try { _transport?.Stop(); } catch { }
            _cts.Dispose();
        }
    }
}
