using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;

namespace AppLogging
{
    /// <summary>
    /// OpenTelemetry resends the logs it kept on disk every 60 seconds. A scheduled program is gone before that,
    /// so without this wait the logs of an outage would stay on disk for good.
    /// </summary>
    internal static class BufferDrain
    {
        private static readonly TimeSpan OneResend = TimeSpan.FromSeconds(70);

        // What is older was written for another platform address, or cannot be sent: do not wait for it at every run
        private static readonly TimeSpan OldestWaitedFor = TimeSpan.FromDays(2);

        public static void Wait(string directory, Uri platform)
        {
            if (directory == null || !HasFiles(directory) || !IsReachable(platform))
            {
                return;
            }
            var deadline = DateTime.UtcNow + OneResend;
            while (HasFiles(directory) && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(500);
            }
        }

        private static bool HasFiles(string directory) =>
            new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories)
                .Any(file => file.LastWriteTimeUtc > DateTime.UtcNow - OldestWaitedFor);

        private static bool IsReachable(Uri platform)
        {
            using (var client = new TcpClient())
            {
                try
                {
                    return client.ConnectAsync(platform.Host, platform.Port).Wait(TimeSpan.FromSeconds(3));
                }
                catch (AggregateException)
                {
                    return false;
                }
            }
        }
    }
}
