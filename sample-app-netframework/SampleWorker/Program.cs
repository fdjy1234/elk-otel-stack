using System;
using System.ServiceProcess;
using AppLogging;

namespace SampleWorker
{
    internal static class Program
    {
        /// <summary>
        /// SampleWorker.exe                      Windows service, or a console window when started by hand
        /// SampleWorker.exe run-once [job]       one run for the task scheduler: exit code 0 is success, 1 is failure
        /// </summary>
        private static int Main(string[] args)
        {
            var runOnce = args.Length > 0 && args[0] == "run-once";
            AppLog.Start();
            try
            {
                if (runOnce)
                {
                    return RunOnce(args.Length > 1 ? args[1] : "sync-orders") ? 0 : 1;
                }

                var service = new WorkerService();
                if (Environment.UserInteractive)
                {
                    service.StartWork();
                    Console.WriteLine("執行中，按 Enter 結束");
                    Console.ReadLine();
                    service.StopWork();
                }
                else
                {
                    ServiceBase.Run(service); // returns after the service has stopped
                }
                return 0;
            }
            finally
            {
                AppLog.Stop(sendBuffered: runOnce); // sends what is still in memory
            }
        }

        private static bool RunOnce(string job)
        {
            switch (job)
            {
                case "sync-orders": return AppLog.RunJob(job, OrderJobs.SyncOrders);
                case "import-prices": return AppLog.RunJob(job, OrderJobs.ImportPrices);
                default: throw new ArgumentException("Unknown job: " + job);
            }
        }
    }
}
