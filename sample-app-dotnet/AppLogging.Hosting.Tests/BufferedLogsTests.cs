using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace AppLogging.Hosting.Tests;

/// <summary>How long a short program waits for the logs that an earlier run could not send.</summary>
public sealed class BufferedLogsTests : IDisposable
{
    // Far more than a test takes, so that reaching it fails the test
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(2);

    private readonly string directory = TestApp.CreateDirectory();
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly Uri platform;

    public BufferedLogsTests()
    {
        listener.Start();
        platform = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        listener.Dispose();
        Directory.Delete(directory, recursive: true);
    }

    // As the exporter names them: one folder per kind of data and platform address
    private string AddFile(TimeSpan age = default)
    {
        // One level at a time, so that each is private whatever the umask
        var logs = TestApp.CreateDirectory(Path.Combine(directory, "logs"));
        var file = Path.Combine(TestApp.CreateDirectory(Path.Combine(logs, "0123")), "a.blob");
        File.WriteAllText(file, "log");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow - age);
        return file;
    }

    [Fact]
    public async Task Without_files_it_does_not_wait()
    {
        await BufferDrain.WaitAsync(directory, platform, Limit, Cancellation).WaitAsync(AtOnce, Cancellation);

        Assert.False(listener.Pending(), "It connected to the platform");
    }

    [Fact]
    public async Task Files_that_are_too_old_are_not_waited_for()
    {
        AddFile(TimeSpan.FromDays(2) + TimeSpan.FromMinutes(1));

        await BufferDrain.WaitAsync(directory, platform, Limit, Cancellation).WaitAsync(AtOnce, Cancellation);

        Assert.False(listener.Pending(), "It connected to the platform");
    }

    [Fact]
    public async Task Unreachable_platform_is_not_waited_for()
    {
        AddFile();
        listener.Stop();

        await BufferDrain.WaitAsync(directory, platform, Limit, Cancellation)
            .WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
    }

    [Fact]
    public async Task Waits_until_the_files_are_gone()
    {
        var file = AddFile(TimeSpan.FromDays(1));

        var wait = BufferDrain.WaitAsync(directory, platform, Limit, Cancellation);
        await Task.Delay(TimeSpan.FromSeconds(1), Cancellation);
        Assert.False(wait.IsCompleted, "It did not wait");

        File.Delete(file);
        await wait.WaitAsync(AtOnce, Cancellation);
    }

    [Fact]
    public async Task Gives_up_after_the_limit()
    {
        AddFile();
        var started = Stopwatch.GetTimestamp();

        await BufferDrain.WaitAsync(directory, platform, TimeSpan.FromSeconds(1), Cancellation)
            .WaitAsync(TimeSpan.FromSeconds(5), Cancellation);

        Assert.True(Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(0.9), "It did not wait");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancellation_ends_the_wait_without_an_exception(bool before)
    {
        AddFile();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        if (before)
        {
            await stopping.CancelAsync();
        }

        var wait = BufferDrain.WaitAsync(directory, platform, Limit, stopping.Token);
        if (!before)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), Cancellation);
            Assert.False(wait.IsCompleted, "It did not wait");
            await stopping.CancelAsync();
        }

        await wait.WaitAsync(AtOnce, Cancellation);
    }

    // Listing the files of a file fails, also for root
    [Theory]
    [InlineData("a.blob")]
    [InlineData("missing")]
    public async Task Unreadable_buffer_is_ignored(string name)
    {
        var path = Path.Combine(Path.GetDirectoryName(AddFile())!, name);

        await BufferDrain.WaitAsync(path, platform, Limit, Cancellation).WaitAsync(AtOnce, Cancellation);
    }

    [Fact]
    public async Task Host_waits_for_its_own_buffer()
    {
        var file = AddFile();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = directory });
        builder.Configuration["AppLog:ServiceName"] = "test";
        builder.Configuration["AppLog:Endpoint"] = platform.AbsoluteUri;
        builder.Configuration["AppLog:BufferDirectory"] = directory;
        builder.AddAppLog();
        using var host = builder.Build(); // not started, so that nothing sends the file

        var wait = host.SendBufferedLogsAsync(Cancellation);
        await Task.Delay(TimeSpan.FromSeconds(1), Cancellation);
        Assert.False(wait.IsCompleted, "It did not wait");

        File.Delete(file);
        await wait.WaitAsync(AtOnce, Cancellation);
    }

    [Fact]
    public async Task Host_without_a_buffer_does_not_wait()
    {
        using var host = Host.CreateApplicationBuilder().Build(); // without AddAppLog

        await host.SendBufferedLogsAsync(Cancellation).WaitAsync(AtOnce, Cancellation);
    }
}
