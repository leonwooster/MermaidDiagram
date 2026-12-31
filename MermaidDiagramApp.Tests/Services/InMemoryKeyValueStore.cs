using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Isolated, non-persistent <see cref="IKeyValueStore"/> for tests. Each instance starts empty, so
/// tests never share state through <see cref="PortableKeyValueStore.Instance"/> (a real settings
/// file that parallel test classes would otherwise race on).
/// </summary>
internal sealed class InMemoryKeyValueStore : IKeyValueStore
{
    private readonly Dictionary<string, object> _values = new();

    public int Count => _values.Count;

    public bool TryGetValue(string key, out object? value)
    {
        var found = _values.TryGetValue(key, out var stored);
        value = stored;
        return found;
    }

    public void Set(string key, object value) => _values[key] = value;
}
