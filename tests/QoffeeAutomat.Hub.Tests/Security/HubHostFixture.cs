namespace QoffeeAutomat.Hub.Tests.Security;

/// <summary>
/// One hub with the first-run setup done and the administrator signed in (<see cref="HubTestHost.StartAsync"/>), shared by the tests of one class
/// (<c>IClassFixture</c>) that only read: they look at the endpoints, send requests that the hub refuses before any handler runs, or read as the
/// administrator. A test that signs in with a password, changes an account or a setting, or moves the clock starts a <see cref="HubTestHost"/> of
/// its own. xUnit runs the tests of a class one after the other and classes in parallel, so no two tests use the fixture at the same time.
/// </summary>
public sealed class HubHostFixture : IAsyncLifetime
{
    private HubTestHost? _host;

    internal HubTestHost Host => _host ?? throw new InvalidOperationException("The hub of the fixture has not been started.");

    public async Task InitializeAsync() => _host = await HubTestHost.StartAsync();

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }
}
