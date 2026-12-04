using DotFoundry.Events;

namespace Northwind.Projects;

/// <summary>A task was finished: published by the "Done" action; any subscriber may listen (here, the dependencies).</summary>
public sealed record TaskCompleted(int TaskNo, string ProjectCode) : IIntegrationEvent;
