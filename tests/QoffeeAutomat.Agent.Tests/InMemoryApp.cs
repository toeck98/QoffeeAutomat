using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace QoffeeAutomat.Agent.Tests;

/// <summary>
/// A product host (<c>AgentHost.Build</c>, <c>HubHost.Build</c>) on the in-memory <see cref="TestServer"/> of ASP.NET Core instead of Kestrel: no
/// port, no TLS, HTTP requests and WebSockets stay in the process. It replaces <c>WebApplicationFactory</c>, which started the entry point through
/// <c>HostFactoryResolver</c> and a process-wide <c>DiagnosticListener</c> and could therefore not start hosts in parallel. Everything that a host
/// needs is handed to it (<see cref="HostArguments"/>, the service hook of the build) and nothing goes through the environment of the process, so
/// the test classes run in parallel. The host starts once, on <see cref="StartAsync"/> or on the first use of <see cref="Services"/>,
/// <see cref="Server"/> or <see cref="CreateClient"/>, and stops on dispose. The file is shared with <c>QoffeeAutomat.Hub.Tests</c>.
/// </summary>
internal sealed class InMemoryApp : IAsyncDisposable
{
    private readonly Func<WebApplication> _build;
    private readonly Lock _gate = new();
    private Task<WebApplication>? _starting;
    private bool _disposed;

    /// <param name="build">Builds the host; its service hook must call <see cref="UseTestServer"/>.</param>
    public InMemoryApp(Func<WebApplication> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        _build = build;
    }

    /// <summary>The services of the running host; starts it on first use.</summary>
    public IServiceProvider Services => Started.Services;

    /// <summary>The in-memory server of the running host, for handlers and WebSocket clients; starts it on first use.</summary>
    public TestServer Server => Started.GetTestServer();

    private WebApplication Started => EnsureStartedAsync().GetAwaiter().GetResult();

    /// <summary>
    /// The ASP.NET Core options of a test host (<c>AgentOptions.PassThrough</c>, <c>HubOptions.PassThrough</c>):
    /// <list type="bullet">
    /// <item>The environment Development and the name of the product assembly, as <c>WebApplicationFactory</c> passed them to the entry
    /// point. In Development the host reads
    /// <c>&lt;applicationName&gt;.staticwebassets.runtime.json</c> next to that assembly (the build copies it into the output of the test project),
    /// so the files of the UI are served from the projects and the packages without a publish. A product host started without these options
    /// stays in Production.</item>
    /// <item>The output directory of the test project as the content root, whatever the working directory of the test runner is.</item>
    /// <item>No reload of the configuration files on change: no <c>FileSystemWatcher</c> (an inotify instance on Linux) per host.</item>
    /// </list>
    /// </summary>
    /// <param name="applicationName">The name of the product assembly: <c>QoffeeAutomat.Agent</c> or <c>QoffeeAutomat.Hub</c>.</param>
    /// <returns>The arguments for the pass-through of the host options.</returns>
    public static IReadOnlyList<string> HostArguments(string applicationName)
    {
        return
        [
            "--environment", Environments.Development,
            "--applicationName", applicationName,
            "--contentRoot", AppContext.BaseDirectory,
            "--hostBuilder:reloadConfigOnChange", "false",
        ];
    }

    /// <summary>
    /// Replaces Kestrel by the <see cref="TestServer"/> and the console lifetime by one that does nothing, as <c>UseTestServer</c> does for a web
    /// host builder. Call it from the service hook of the build; it runs after the product's own registrations.
    /// </summary>
    /// <param name="services">The services of the host.</param>
    public static void UseTestServer(IServiceCollection services)
    {
        services.RemoveAll<IServer>();
        services.AddSingleton<IServer, TestServer>();
        services.RemoveAll<IHostLifetime>();
        services.AddSingleton<IHostLifetime>(new NoopHostLifetime());
    }

    /// <summary>Builds and starts the host; later calls wait for the same start.</summary>
    /// <returns>A task that completes when the host runs.</returns>
    public Task StartAsync() => EnsureStartedAsync();

    /// <summary>Creates a client of the in-memory server that neither keeps cookies nor follows redirects; starts the host on first use.</summary>
    /// <param name="baseAddress">The base address; an https address makes the requests secure.</param>
    /// <returns>The client.</returns>
    public HttpClient CreateClient(Uri baseAddress) => new(Server.CreateHandler()) { BaseAddress = baseAddress };

    /// <summary>Stops and disposes the host, if it was started.</summary>
    /// <returns>A task that completes when the host is gone.</returns>
    public async ValueTask DisposeAsync()
    {
        Task<WebApplication>? starting;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            starting = _starting;
        }

        if (starting is null)
        {
            return;
        }

        // A host that failed to build or to start was disposed where it failed.
        await ((Task)starting).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!starting.IsCompletedSuccessfully)
        {
            return;
        }

        WebApplication app = await starting;
        try
        {
            await app.StopAsync();
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    private Task<WebApplication> EnsureStartedAsync()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // The build and the start run on a pool thread. A test that uses Services or Server first blocks its own thread until the host runs (as
            // WebApplicationFactory did), and the start never waits for the synchronization context of xUnit that the blocked thread belongs to.
            return _starting ??= Task.Run(StartCoreAsync);
        }
    }

    private async Task<WebApplication> StartCoreAsync()
    {
        WebApplication app = _build();
        try
        {
            await app.StartAsync();
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    /// <summary>The host neither waits for Ctrl+C nor listens to the signals of the process; the test stops it.</summary>
    private sealed class NoopHostLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
