using System.Net.Sockets;

namespace AppLogging.Hosting;

/// <summary>
/// OpenTelemetry resends what it kept on disk every 60 seconds. A program that runs once is gone before that, so
/// without this wait the logs of an outage would stay on disk for good.
/// </summary>
internal static class BufferDrain
{
    public static readonly TimeSpan OneResend = TimeSpan.FromSeconds(70);

    // What is older is not sent any more: do not wait for it at every run
    private static readonly TimeSpan OldestWaitedFor = TimeSpan.FromDays(2);

    /// <summary>Waits until the files are gone, but no longer than the limit. Never throws.</summary>
    public static async Task WaitAsync(
        string directory, Uri platform, TimeSpan limit, CancellationToken cancellationToken)
    {
        try
        {
            if (!HasFiles(directory))
            {
                return;
            }
            await ConnectAsync(platform, cancellationToken);
            using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            end.CancelAfter(limit);
            while (HasFiles(directory))
            {
                await Task.Delay(500, end.Token);
            }
        }
        catch (Exception)
        {
            // Canceled, out of time, or the files cannot be read. They stay where they are, and the program goes on.
        }
    }

    private static bool HasFiles(string directory) =>
        new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories)
            .Any(file => file.LastWriteTimeUtc > DateTime.UtcNow - OldestWaitedFor);

    // Throws when the platform refuses, or does not answer in time
    private static async Task ConnectAsync(Uri platform, CancellationToken cancellationToken)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        end.CancelAfter(TimeSpan.FromSeconds(3));
        using var client = new TcpClient();
        await client.ConnectAsync(platform.Host, platform.Port, end.Token);
    }
}
