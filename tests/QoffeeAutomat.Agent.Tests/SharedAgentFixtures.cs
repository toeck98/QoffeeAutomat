using QoffeeAutomat.Agent.Tests.Api;

namespace QoffeeAutomat.Agent.Tests;

/// <summary>
/// One started agent without the first-run setup, shared by the tests of one class (<c>IClassFixture</c>) that only read: they send GET requests or
/// requests that the agent refuses before any handler runs, or look at the endpoints of the host. A test that changes settings, sets the password,
/// pairs or makes a sign-in attempt starts a <see cref="TestAgent"/> of its own. xUnit runs the tests of a class one after the other and classes
/// in parallel, so no two tests use the fixture at the same time.
/// </summary>
public sealed class StartedAgentFixture : IAsyncLifetime, IDisposable
{
    private readonly TempDataDirectory _data = new();

    public StartedAgentFixture()
    {
        Agent = new TestAgent(_data.Path);
    }

    internal TestAgent Agent { get; }

    public Task InitializeAsync() => Agent.StartAsync();

    /// <summary>Stops the agent; xUnit calls it before <see cref="Dispose"/>.</summary>
    public async Task DisposeAsync() => await Agent.DisposeAsync();

    /// <summary>Removes the data directory once the agent is stopped.</summary>
    public void Dispose() => _data.Dispose();
}

/// <summary>
/// One agent with the first-run setup done and a signed-in client (<see cref="ApiTestHost"/>), shared by the tests of one class that only read
/// through the API. The same rules as for <see cref="StartedAgentFixture"/> apply.
/// </summary>
public sealed class ApiHostFixture : IAsyncLifetime
{
    private ApiTestHost? _host;

    internal ApiTestHost Host => _host ?? throw new InvalidOperationException("The agent of the fixture has not been started.");

    public async Task InitializeAsync() => _host = await ApiTestHost.StartAsync();

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }
}
