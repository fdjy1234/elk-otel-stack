using System;
using System.Configuration;
using System.ServiceProcess;
using System.Threading;
using AppLogging;

namespace SampleWorker
{
    /// <summary>Runs the job again and again until Windows stops the service.</summary>
    internal sealed class WorkerService : ServiceBase
    {
        private readonly ManualResetEvent stopping = new ManualResetEvent(false);
        private readonly TimeSpan interval = TimeSpan.FromSeconds(int.Parse(ConfigurationManager.AppSettings["IntervalSeconds"]));
        private Thread thread;

        public WorkerService()
        {
            ServiceName = "SampleWorker";
            CanShutdown = true;
        }

        public void StartWork()
        {
            thread = new Thread(() =>
            {
                do
                {
                    // A failed run is logged, and the next one starts as usual
                    AppLog.RunJob("sync-orders", OrderJobs.SyncOrders);
                }
                while (!stopping.WaitOne(interval));
            });
            thread.Start();
        }

        /// <summary>Lets the current run finish.</summary>
        public void StopWork()
        {
            stopping.Set();
            thread.Join();
        }

        protected override void OnStart(string[] args) => StartWork();

        protected override void OnStop() => StopWork();

        protected override void OnShutdown() => Stop(); // Windows is shutting down
    }
}
