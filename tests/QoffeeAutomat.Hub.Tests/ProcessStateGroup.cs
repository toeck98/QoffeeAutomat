namespace QoffeeAutomat.Hub.Tests;

/// <summary>
/// The test classes that measure or change state of the whole process, for example the CPU time of the process in <c>MetricLoadTests</c>. xUnit
/// runs a collection with <see cref="CollectionDefinitionAttribute.DisableParallelization"/> on its own, after all parallel collections have
/// finished, so the hosts of other tests neither add CPU time to such a measurement nor see the changed state.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessStateGroup
{
    /// <summary>The name of the collection, for <c>[Collection(ProcessStateGroup.Name)]</c>.</summary>
    public const string Name = "ProcessState";
}
