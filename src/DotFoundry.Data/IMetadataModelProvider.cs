using DotFoundry.Metadata;

namespace DotFoundry.Data;

/// <summary>
/// The tenant's current <see cref="MetadataModel"/>. Installing an extension compiles a new one and
/// <see cref="Replace"/> swaps the reference atomically; existing <c>DbContext</c> instances keep theirs.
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
