using System.Diagnostics;
using System.Net.Http;
using DiskSpaceMonitor;

namespace BusySunflower;

/// <summary>Writes how every request to the network has ended and how long it took. The address itself is not written.</summary>
internal sealed class TimedNet(RunLog log) : DelegatingHandler(new SocketsHttpHandler
{
    // As in the common code: a redirect could carry the key to another address.
    AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15),
})
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var operation = request.RequestUri?.Host switch
        {
            "api.github.com" => "net_versions",
            "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" => "net_download",
            _ => "net_feedback",
        };
        var since = Stopwatch.GetTimestamp();
        try
        {
            var response = await base.SendAsync(request, cancel).ConfigureAwait(false);
            log.Work(operation, ((int)response.StatusCode).ToString(), Stopwatch.GetElapsedTime(since), failed: (int)response.StatusCode >= 400);
            return response;
        }
        catch (Exception error)
        {
            log.Work(operation, error.GetType().Name, Stopwatch.GetElapsedTime(since), failed: true);
            throw;
        }
    }
}

/// <summary>The same for wsl.exe. Names of the systems and paths are not written.</summary>
internal sealed class TimedWsl(RunLog log, IWslCommands wsl) : IWslCommands
{
    public Task<string> ResolveAsync(string configured) => Tell("wsl_list", () => wsl.ResolveAsync(configured), _ => "found");
    public Task<IReadOnlyList<string>> RunningAsync() => Tell("wsl_running", wsl.RunningAsync, names => names.Count > 0 ? "some" : "none");
    public Task<string> ToLinuxPathAsync(string distribution, string windowsPath) => Tell("wsl_path", () => wsl.ToLinuxPathAsync(distribution, windowsPath), _ => "given");

    public Process Start(string distribution, IEnumerable<string> command)
    {
        var since = Stopwatch.GetTimestamp();
        try
        {
            var started = wsl.Start(distribution, command);
            log.Work("wsl_start", "started", Stopwatch.GetElapsedTime(since), always: true);
            return started;
        }
        catch (Exception error)
        {
            log.Work("wsl_start", error.GetType().Name, Stopwatch.GetElapsedTime(since), failed: true, always: true);
            throw;
        }
    }

    private async Task<T> Tell<T>(string operation, Func<Task<T>> ask, Func<T, string> outcome)
    {
        var since = Stopwatch.GetTimestamp();
        try
        {
            var answer = await ask();
            log.Work(operation, outcome(answer), Stopwatch.GetElapsedTime(since));
            return answer;
        }
        catch (Exception error)
        {
            // A slow answer is asked for again. When that did not help, the line wsl_agent tells about the failure, once.
            log.Work(operation, error.GetType().Name, Stopwatch.GetElapsedTime(since), failed: error is not TimeoutException);
            throw;
        }
    }
}
