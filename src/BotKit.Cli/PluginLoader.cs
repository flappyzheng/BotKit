#nullable enable
using System.Reflection;
using System.Runtime.Loader;

namespace BotKit.Cli;

/// <summary>
/// 插件程序集加载上下文：优先从插件所在目录解析依赖；
/// BotKit.Core 始终回落到默认上下文，保证 IBotScenarioProvider 类型标识一致。
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly string _pluginDirectory;

    public PluginLoadContext(string pluginPath)
        : base(isCollectible: true)
    {
        _pluginDirectory = Path.GetDirectoryName(Path.GetFullPath(pluginPath)) ?? ".";
    }

    public string PluginDirectory => _pluginDirectory;

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (string.Equals(assemblyName.Name, "BotKit.Core", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var candidate = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
        if (File.Exists(candidate))
        {
            return LoadFromAssemblyPath(candidate);
        }

        return null;
    }
}

internal sealed class PluginCatalog : IDisposable
{
    private readonly List<IBotScenarioProvider> _providers = new();
    private readonly List<AssemblyLoadContext> _contexts = new();

    public IReadOnlyList<IBotScenarioProvider> Providers => _providers;

    public void LoadPlugin(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("插件程序集不存在: " + fullPath, fullPath);
        }

        var context = new PluginLoadContext(fullPath);
        _contexts.Add(context);
        var assembly = context.LoadFromAssemblyPath(fullPath);
        LoadProvidersFromAssembly(assembly);
    }

    public void LoadProvidersFromAssembly(Assembly assembly)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t != null).ToArray()!;
        }

        foreach (var type in types)
        {
            if (type.IsAbstract || type.IsInterface) continue;
            if (!typeof(IBotScenarioProvider).IsAssignableFrom(type)) continue;
            if (type.GetConstructor(Type.EmptyTypes) == null) continue;
            var provider = (IBotScenarioProvider?)Activator.CreateInstance(type);
            if (provider != null)
            {
                _providers.Add(provider);
            }
        }
    }

    public void Dispose()
    {
        foreach (var context in _contexts)
        {
            context.Unload();
        }

        _contexts.Clear();
    }
}
