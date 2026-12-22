#nullable enable
using System;
using System.Collections.Generic;
using NetSync;

namespace BotKit.NetSync
{
    public enum NetSyncBotRole
    {
        /// <summary>纯客户端连远端 Host/Server（默认）。</summary>
        Client,
        /// <summary>本地单机模式（无传输层）。</summary>
        Local,
        /// <summary>本地 Host（服务器 + 本地客户端，监听端口接受其他 Bot 接入）。</summary>
        Host,
    }

    /// <summary>NetSyncBotClient 连接与驱动参数。</summary>
    public sealed class NetSyncBotOptions
    {
        public NetSyncBotRole Role { get; set; } = NetSyncBotRole.Client;

        public string Host { get; set; } = "127.0.0.1";

        public int Port { get; set; } = 28800;

        /// <summary>传输层工厂；默认使用 TcpNetTransport。Local 模式不需要。</summary>
        public Func<INetTransport>? TransportFactory { get; set; }

        /// <summary>驱动循环间隔毫秒（Poll + Tick）。</summary>
        public int LoopIntervalMs { get; set; } = 5;

        /// <summary>每次 Tick 传入的固定步长（秒）。0 表示使用真实经过时间。</summary>
        public double FixedDeltaSeconds { get; set; } = 0;

        /// <summary>客户端场景对象的 netId（0 表示不自动注册）。</summary>
        public uint NetId { get; set; }

        /// <summary>客户端场景对象的组件工厂（与 netId 配合；仅注册一次）。</summary>
        public Func<IReadOnlyList<object>>? BehavioursFactory { get; set; }

        /// <summary>网络对象 Spawn 时的预制体工厂（prefabKey → 组件列表）。</summary>
        public Func<uint, string, object[]?>? PrefabSpawnHandler { get; set; }

        /// <summary>World 创建后的配置回调（例如挂载握手令牌、调整参数）。</summary>
        public Action<NetWorld, INetTransport?>? ConfigureWorld { get; set; }

        /// <summary>连接就绪的最长等待毫秒。</summary>
        public int ReadyTimeoutMs { get; set; } = 10_000;
    }
}
