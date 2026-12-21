namespace Couch.Tests.Performance;

/// <summary>
/// Budgets that read the process's memory or time run alone, after the parallel tests, so another
/// test allocating at the same moment cannot push them over.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PerformanceCollection
{
    public const string Name = "Performance budgets";
}
