using DotFoundry.Metadata;

namespace DotFoundry.Data;

/// <summary>
/// El <see cref="MetadataModel"/> vigente del tenant. Al instalar una extensión se compila uno nuevo y
/// <see cref="Replace"/> intercambia la referencia de forma atómica; los <c>DbContext</c> que ya existen siguen con el suyo.
/// </summary>
public interface IMetadataModelProvider
{
    MetadataModel Current { get; }
    void Replace(MetadataModel model);
}

public sealed class MetadataModelProvider(MetadataModel initial) : IMetadataModelProvider
{
    private volatile MetadataModel _current = initial;
    public MetadataModel Current => _current;
    public void Replace(MetadataModel model) => _current = model;
}
