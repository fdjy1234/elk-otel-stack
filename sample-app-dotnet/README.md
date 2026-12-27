# .NET 11 範例：把 log 送進平台

| 專案 | 用途 | 服務名稱 |
|------|------|----------|
| `AppLogging.Hosting` | 各系統共用的套件，負責送 log 並自動帶入共同欄位 | |
| `SampleRazorPages` | Razor Pages 網站，http://localhost:8093 | `sample-dotnet-razorpages` |
| `SampleBlazor` | Blazor（互動式伺服器）網站，http://localhost:8092 | `sample-dotnet-blazor` |
| `SampleApi` | API，http://localhost:8080 | `sample-dotnet-api` |
| `SampleWorker` | 背景程式：常駐 | `sample-dotnet-worker` |
| `SampleWorker` | 背景程式：單次工作，給排程器啟動 | `sample-dotnet-job` |

## 執行範例

在專案根目錄執行（改密碼的方式見[主 README](../README.md)）：

```bash
# 改過密碼（有 .env.local）時，先執行下一行（拿掉開頭的 #），讓 docker compose 讀它
# export COMPOSE_ENV_FILES=.env,.env.local
# 平台和常駐的範例
docker compose -f docker-compose.yml -f docker-compose.dotnet.yml up -d --build --wait
# 單次工作；最後加 --fail 可模擬失敗
docker compose -f docker-compose.yml -f docker-compose.dotnet.yml run --rm --build sample-dotnet-job product-count
```

單次工作的結束代碼：0 成功、1 失敗或取消、2 參數錯誤。

到兩個網站按各個按鈕，再到 Kibana（http://localhost:5601）的 Discover，選 `logs-*`，查詢
`service.name : "sample-dotnet-blazor"`。頁面會顯示該次操作的 `trace.id`，用 `trace.id : "<編號>"`
可以查出同一次操作的所有 log，包含它呼叫的 API。

## 接入自己的系統

需要 .NET 11。套件依賴 ASP.NET Core，背景程式的主機也要安裝 ASP.NET Core 執行環境。

三步：

1. 參考套件專案（路徑依實際位置調整）：

   ```bash
   dotnet add reference ../AppLogging.Hosting/AppLogging.Hosting.csproj
   ```

2. 在 `appsettings.json` 填系統名稱和平台位址：

   ```json
   {
     "AppLog": {
       "ServiceName": "order-web",
       "Endpoint": "http://localhost:4318"
     }
   }
   ```

3. 建立 `builder` 後呼叫 `builder.AddAppLog();`。要用 `builder.Logging.ClearProviders()` 時，放在它之前；
   放在之後，log 就不會送到平台。

寫 log 用內建的 `ILogger`。請求、帳號、`trace.id`、未處理的例外都自動記錄。業務資料放在訊息的
`{app.*}` 欄位；要套用到一段程式的所有 log，用
`logger.BeginScope("Order {app.order_id}", orderId)`。

### 網站（Razor Pages、MVC、API）

```csharp
using AppLogging.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.AddAppLog();
builder.Services.AddRazorPages();

var app = builder.Build();
app.MapRazorPages();
app.MapPost("/orders/{id}", (string id, ILogger<Program> logger) =>
    logger.LogInformation("Order {app.order_id} created", id));
app.Run();
```

### Blazor（互動式伺服器）

`Program.cs` 一樣只多一行：

```csharp
using AppLogging.Hosting;
using OrderWeb.Components; // App 所在的命名空間，換成自己的專案名稱

var builder = WebApplication.CreateBuilder(args);
builder.AddAppLog();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
```

元件（例如 `Components/Pages/Orders.razor`）裡照常寫 log，每次按鈕操作有自己的 `trace.id`，並帶有頁面網址和登入帳號：

```razor
@page "/orders"
@rendermode InteractiveServer
@inject ILogger<Orders> Logger

<button @onclick="Create">建立訂單</button>

@code {
    private void Create() => Logger.LogInformation("Order {app.order_id} created", "A1001");
}
```

### 背景程式

用 `dotnet new worker` 的專案。每次執行的工作包在 `JobRunner.RunAsync`：它給這次執行一個 `trace.id`，
結束時記下成功、失敗或取消，以及花費秒數。單次工作的 `Program.cs`：

```csharp
using AppLogging.Hosting;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    ContentRootPath = AppContext.BaseDirectory, // 排程器可能從別的資料夾啟動程式
});
builder.AddAppLog();

using var host = builder.Build(); // 結束時送出還沒送的 log
await host.StartAsync(); // 沒有啟動的 host，這次執行不會有 trace.id
// Ctrl+C、SIGTERM、docker stop 時取消工作
var stopping = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

var exitCode = 0;
try
{
    await host.Services.GetRequiredService<JobRunner>().RunAsync(
        "nightly-report",
        async token =>
        {
            await Task.Delay(100, token); // 換成實際的工作，token 要一路傳下去
        },
        stopping);
}
catch (Exception)
{
    exitCode = 1; // 失敗或取消，JobRunner 已經記下
}

await host.SendBufferedLogsAsync(stopping); // 補送先前平台停機時留下的 log，沒有就立即返回
await host.StopAsync();
return exitCode;
```

常駐程式在 `BackgroundService` 的迴圈裡呼叫同一個方法，寫法見
[ProductCountService.cs](SampleWorker/ProductCountService.cs)。

### 自訂的追蹤與指標

系統自己的 `ActivitySource` 和 `Meter` 要另外註冊：

```csharp
// using OpenTelemetry.Metrics; using OpenTelemetry.Trace;
builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddSource("order-web"));
builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter("order-web"));
```

## 設定

寫在 `appsettings.json` 的 `AppLog` 區段；環境變數用 `AppLog__ServiceName` 這種寫法。

| 名稱 | 說明 | 預設值 |
|------|------|--------|
| `ServiceName` | 系統名稱，**必填** | |
| `Environment` | `development`、`staging` 或 `production` | `development` |
| `Endpoint` | 平台位址（OTLP HTTP） | `http://localhost:4318` |
| `MinimumLevel` | 低於此等級的 log 不送出 | `Information` |
| `BufferDirectory` | 平台連不上時的暫存位置 | 程式資料夾下的 `App_Data/log-buffer` |

`Microsoft.*` 與 `System.*` 類別只送出 `Warning` 以上。

不記錄請求的網址：`/health`、`/health/live`、`/health/ready`，以及 Blazor 自己用的 `/_blazor`、`/_framework`。
`/health/claims` 之類的其他網址照常記錄。

程式用 `IExceptionHandler` 等方式把例外轉成 4xx 回應（例如 404）時，記為 `Warning`；其他未處理的例外記為 `Error`。

## 共同欄位

和 .NET Framework 的系統相同，定義在[共同欄位表](../sample-app-netframework/README.md#共同欄位)。
`user.id` 取自 `User.Identity.Name`。自訂欄位一律以 `app.` 開頭，不要記錄密碼或表單內容。

## 平台連不上時

應用程式照常執行，log 先寫入暫存位置，約每 60 秒重試，連上後自動補送，並保留原本的時間。
這項功能在 OpenTelemetry 仍屬實驗性質。

- 單次工作通常不到 60 秒就結束，所以結束前要呼叫 `SendBufferedLogsAsync`（寫法見[背景程式](#背景程式)）：
  有先前留下的 log 且平台連得上時，最多等 70 秒讓它們送完；沒有呼叫，那些 log 不會補送。
- 暫存依平台位址分開存放，更改 `Endpoint` 後，舊位址留下的 log 不會補送，單次工作在接下來兩天內每次會多等約 70 秒。
- 暫存超過 2 天的資料會丟棄。log、追蹤、指標各最多暫存 50 MB，滿了以後新的資料不再暫存。

啟動時看到 `Log buffer directory is not writable`，表示沒有暫存：程式照常執行，但停機期間的 log 會遺失。
常見原因是專案資料夾可被群組寫入（Ubuntu 一般帳號建立的檔案預設如此）。兩種解法擇一：

- 把 `AppLog:BufferDirectory` 設成自己專用目錄的絕對路徑，例如 `/home/<帳號>/.order-web/log-buffer`。
  不存在的目錄會自動建成只有自己能存取；各系統用不同目錄。
- 移除專案資料夾的群組寫入權限：`chmod -R g-w <專案資料夾>`。上層資料夾也不可讓群組寫入。

## 已知限制

暫存與背景程式：

- 暫存位置或它的任一上層目錄若可被其他帳號或群組寫入（例如 `/tmp` 下的任何位置），就不暫存，
  解法見[平台連不上時](#平台連不上時)。用 IIS 時，讓應用程式集區帳號可寫入、其他帳號不可寫入。
- 單次工作在平台停機時執行，暫存的 log 要到下次在同一台主機、用同一個暫存位置執行，
  而且有呼叫 `SendBufferedLogsAsync` 時才補送。
- 在容器裡，沒有掛載磁碟區（例如掛在 `/app/App_Data`）時，暫存的 log 隨容器刪除而遺失。
- 平台接受連線卻不回應時，程式結束會慢約 15 秒。容器的停止期限要設長一點，例如 compose 的
  `stop_grace_period: 30s`（預設 10 秒，到期會強制結束）。

網站：

- 正式環境要保存 Data Protection 金鑰，否則每次重新部署，使用者都要重新登入。
- 程式自己呼叫 `UsePathBase` 時，健康檢查和 Blazor 的連線也會有請求 log。請改在 IIS 或伺服器設定基底路徑。
- `UseStaticFiles` 提供的檔案會有請求 log，請改用 `MapStaticAssets`。
- 錯誤頁面本身又失敗時，只記錄原本的例外。
- 支援 IIS 同處理序，但沒有在 IIS 上實測。用 HTTP.sys 且沒有錯誤頁面時，未處理的例外會記兩筆。

Blazor：

- 按鈕操作不是請求，沒有 `client.address`、`http.request.method`、`http.response.status_code`。
- 事件處理還在執行時換頁，之後的 log 記的是目前的頁面；頁面關閉後，沿用最後的頁面和帳號。
- 從頁面啟動、多人共用的背景迴圈，會帶著啟動者的頁面和帳號。不要帶入時這樣啟動：

  ```csharp
  using (ExecutionContext.SuppressFlow())
  {
      _ = Task.Run(RunSharedLoopAsync);
  }
  ```

- APM 會另外出現 SignalR 的 `ComponentHub` 交易。事件以外的例外（例如 `OnInitializedAsync`）在 log 裡查得到，
  APM 的 Errors 畫面可能沒有。

其他：

- `UseSerilog()` 會取代內建的 log 機制，不論順序，log 預設都不會送到平台。
- 啟動時若發現 `ClearProviders()` 放在 `AddAppLog()` 之後，或內建的 `LoggerFactory` 被換掉（例如 `UseSerilog()`），
  會在標準錯誤輸出提醒，程式照常執行。
- 主控台輸出開啟 `IncludeScopes` 時，不再顯示 `SpanId`、`TraceId`。
- `AddAppLog` 不能和 OpenTelemetry 的 `UseOtlpExporter()` 一起使用，否則程式無法啟動。
