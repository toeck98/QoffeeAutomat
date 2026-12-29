namespace QoffeeAutomat.Platform.Windows.Tests;

/// <summary>
/// The test classes that measure state of the whole process, for example its CPU time in <c>SystemMetricBudgetTests</c>. xUnit runs a collection
/// with <see cref="CollectionDefinitionAttribute.DisableParallelization"/> on its own, after all parallel collections have finished, so other
/// tests do not add to such a measurement.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessStateGroup
{
    /// <summary>The name of the collection, for <c>[Collection(ProcessStateGroup.Name)]</c>.</summary>
    public const string Name = "ProcessState";
}
