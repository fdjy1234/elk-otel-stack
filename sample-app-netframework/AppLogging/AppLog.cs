using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Web.Compilation;
using System.Web.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using ConfigurationBuilder = Microsoft.Extensions.Configuration.ConfigurationBuilder;
using ConfigurationManager = System.Configuration.ConfigurationManager;

namespace AppLogging
{
    /// <summary>
    /// Entry point. Call <see cref="Start"/> once in Application_Start or Main, then get a logger with <see cref="For{T}"/>.
    /// A program that is not a website also calls <see cref="Stop"/> before it ends.
    /// Settings come from appSettings in Web.config or App.config: AppLog:ServiceName (required), AppLog:Environment,
    /// AppLog:Endpoint, AppLog:MinimumLevel and AppLog:BufferDirectory.
    /// </summary>
    public static partial class AppLog
    {
        private static ILoggerFactory factory = NullLoggerFactory.Instance;
        private static IDisposable[] providers;
        private static Action waitForBuffer;

        public static ILogger For<T>() => For(typeof(T));

        /// <summary>For static classes, which cannot be a type argument.</summary>
        public static ILogger For(Type type) => new DeferredLogger(() => factory.CreateLogger(type.FullName));

        public static void Start()
        {
            var serviceName = Setting("AppLog:ServiceName", null)
                ?? throw new ConfigurationErrorsException("appSettings 缺少 AppLog:ServiceName（系統名稱）");
            var endpoint = Setting("AppLog:Endpoint", "http://localhost:4318").TrimEnd('/');
            var minimumLevel = (LogLevel)Enum.Parse(typeof(LogLevel), Setting("AppLog:MinimumLevel", "Information"));
            var bufferError = PrepareBuffer(out var bufferDirectory);

            var resource = ResourceBuilder.CreateDefault()
                .AddService(serviceName, serviceVersion: ApplicationVersion())
                .AddAttributes(new Dictionary<string, object>
                {
                    ["deployment.environment"] = Setting("AppLog:Environment", "development"),
                    ["host.name"] = Environment.MachineName,
                    ["os.type"] = "windows", // otherwise the collector fills in its own, which is linux
                });
            var sdkSettings = SdkSettings(bufferDirectory);

            var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.SetMinimumLevel(minimumLevel);
                builder.Services.AddSingleton(sdkSettings);
                builder.AddOpenTelemetry(options =>
                {
                    options.SetResourceBuilder(resource);
                    options.IncludeFormattedMessage = true;
                    options.IncludeScopes = true;
                    options.ParseStateValues = true;
                    options.AddProcessor(new RequestFieldsProcessor());
                    options.AddOtlpExporter(exporter => Configure(exporter, endpoint + "/v1/logs"));
                });
            });

            // Gives every request or job a trace.id, which the logs written during it share
            var tracing = Sdk.CreateTracerProviderBuilder()
                .ConfigureServices(services => services.AddSingleton(sdkSettings))
                .SetResourceBuilder(resource)
                .AddSource(Jobs.Name)
                .AddOtlpExporter(exporter => Configure(exporter, endpoint + "/v1/traces"));
            if (HostingEnvironment.IsHosted)
            {
                tracing.AddAspNetInstrumentation();
            }

            factory = loggerFactory;
            waitForBuffer = () => BufferDrain.Wait(bufferDirectory, new Uri(endpoint));
            providers = new IDisposable[] { loggerFactory, tracing.Build() };
            if (HostingEnvironment.IsHosted)
            {
                HostingEnvironment.RegisterObject(new StopWithWebsite());
            }
            else
            {
                AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
                {
                    var error = e.ExceptionObject as Exception;
                    For(typeof(AppLog)).LogCritical(error, "Unhandled exception: {exception.message}", error?.Message);
                    Stop();
                };
            }

            if (bufferError != null)
            {
                For(typeof(AppLog)).LogWarning(bufferError,
                    "Log buffer directory is not writable; logs are lost while the platform is unreachable");
            }
        }

        /// <summary>
        /// Sends what is still in memory. Websites do not need to call this.
        /// Programs that the task scheduler starts pass true for <paramref name="sendBuffered"/>: when an earlier
        /// run could not reach the platform, this one then stays up to 70 seconds longer to send those logs.
        /// </summary>
        public static void Stop(bool sendBuffered = false)
        {
            if (sendBuffered)
            {
                waitForBuffer?.Invoke();
            }
            foreach (var provider in Interlocked.Exchange(ref providers, null) ?? new IDisposable[0])
            {
                provider.Dispose();
            }
        }

        private static void Configure(OtlpExporterOptions exporter, string url)
        {
            exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
            exporter.Endpoint = new Uri(url);
        }

        // OpenTelemetry reads these from IConfiguration. Passing them here instead of through
        // environment variables keeps applications that share an app pool apart.
        private static IConfiguration SdkSettings(string bufferDirectory)
        {
            var settings = new Dictionary<string, string>();
            if (bufferDirectory != null)
            {
                settings["OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY"] = "disk";
                settings["OTEL_DOTNET_EXPERIMENTAL_OTLP_DISK_RETRY_DIRECTORY_PATH"] = bufferDirectory;
            }
            return new ConfigurationBuilder().AddEnvironmentVariables().AddInMemoryCollection(settings).Build();
        }

        // A log buffer that cannot be written must not stop the application from starting
        private static Exception PrepareBuffer(out string directory)
        {
            directory = Setting("AppLog:BufferDirectory", "~/App_Data/log-buffer");
            if (directory.StartsWith("~"))
            {
                directory = HostingEnvironment.IsHosted
                    ? HostingEnvironment.MapPath(directory)
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, directory.TrimStart('~', '/'));
            }
            try
            {
                Directory.CreateDirectory(directory);
                var probe = Path.Combine(directory, Path.GetRandomFileName());
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                directory = null;
                return e;
            }
        }

        private static string ApplicationVersion() =>
            (HostingEnvironment.IsHosted ? BuildManager.GetGlobalAsaxType().BaseType.Assembly : Assembly.GetEntryAssembly())
                .GetName().Version.ToString();

        private static string Setting(string name, string defaultValue)
        {
            var value = ConfigurationManager.AppSettings[name];
            return string.IsNullOrWhiteSpace(value) ? defaultValue : value;
        }

        // IIS calls this when it recycles or stops the application
        private sealed class StopWithWebsite : IRegisteredObject
        {
            public void Stop(bool immediate)
            {
                AppLog.Stop();
                HostingEnvironment.UnregisterObject(this);
            }
        }
    }
}
