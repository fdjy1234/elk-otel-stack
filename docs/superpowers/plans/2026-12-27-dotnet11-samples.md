# .NET 11 範例專案 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 新增 .NET 11 共用 log 套件，以及使用它的 Razor Pages、Blazor、背景程式範例，並讓現有 API 改用它。

**Architecture:** `AppLogging.Hosting` 以 `builder.AddAppLog()` 設定 OpenTelemetry 的 log、追蹤與指標，經 OTLP HTTP 送到 Collector。共同欄位由一個 log processor 填入，來源依序是 Blazor 連線、`HttpContext`、`app.*` scope。四個程式共用一個 Dockerfile，都放在 `docker-compose.dotnet.yml`。

**Tech Stack:** .NET 11、OpenTelemetry 1.22.0、xunit.v3 4.0.4（Microsoft.Testing.Platform）、Playwright、Docker Compose。

**Spec:** [2026-12-27-dotnet11-samples-design.md](../specs/2026-12-27-dotnet11-samples-design.md)

## Global Constraints

- 目標框架 `net11.0`；所有 `OpenTelemetry.*` 套件用 `1.22.0`。
- 不修改 `sample-app-netframework/` 的程式，只改它的 `README.md`。
- 共同欄位以 `sample-app-netframework/README.md` 的表為準。自訂欄位以 `app.` 開頭，編號用字串。
- 設定名稱：`AppLog:ServiceName`、`Environment`、`Endpoint`、`MinimumLevel`、`BufferDirectory`。
- 主機埠：API 8080、Razor Pages 8091、Blazor 8092；容器內一律 8080。
- 平台停機或暫存位置不可寫，都不能讓應用程式無法啟動。
- 程式碼註解用英文，頁面文字與文件用繁體中文，和現有範例一致。
- commit 前先執行 `/verify`；只改文件或測試的 commit 不用。

**執行測試**（容器裡沒有 .NET SDK，用 Docker；以下稱「執行測試」）：

```bash
docker run --rm --network host -e HTTPS_PROXY -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e TESTINGPLATFORM_TELEMETRY_OPTOUT=1 -v /root/.ccr/ca-bundle.crt:/etc/ssl/certs/ca-certificates.crt:ro -v "$PWD/sample-app-dotnet:/src" -v nuget-cache:/root/.nuget -w /src/AppLogging.Hosting.Tests mcr.microsoft.com/dotnet/sdk:11.0 dotnet test
```

測試專案需要 `global.json`，內容為 `{"test":{"runner":"Microsoft.Testing.Platform"}}`，否則 .NET 11 SDK 會拒絕執行。

## Review Focus

1. 請求結束後仍在執行的背景工作寫 log：不可拋出例外，也不可帶入別的請求的欄位。（Task 2）
2. 使用者中途關閉網頁造成的取消：不可記成 Error。（Task 2）
3. 例外轉到 `/Error` 頁面顯示：`url.path` 要是原本的網址，不是 `/Error`。（Task 2）
4. 背景工作因服務停止而取消：結果是 `canceled`，不是 `failed`。（Task 3）
5. Blazor 按鈕事件在 `await` 之後寫的 log：仍要有頁面、帳號與 `trace.id`。（Task 6）

## 檔案

| 檔案（`sample-app-dotnet/` 下） | 職責 |
|------|------|
| `AppLogging.Hosting/AppLogExtensions.cs` | `AddAppLog()`，組合所有設定 |
| `AppLogging.Hosting/AppLogSettings.cs` | 讀取與檢查設定、準備暫存位置 |
| `AppLogging.Hosting/SharedFieldsProcessor.cs` | 填入共同欄位與 `app.*` scope |
| `AppLogging.Hosting/RequestLogMiddleware.cs` | 請求紀錄與未處理的例外 |
| `AppLogging.Hosting/JobRunner.cs` | 包住一次背景執行 |
| `AppLogging.Hosting/CircuitFields.cs` | 取得 Blazor 目前頁面與帳號 |
| `AppLogging.Hosting.Tests/` | 套件測試，每個類別一個測試檔 |
| `SampleApi/`、`SampleRazorPages/`、`SampleBlazor/`、`SampleWorker/` | 範例程式 |
| `e2e/browser-check.mjs` | 用瀏覽器操作兩個網站 |

另有 `scripts/check-dotnet-samples.sh`（查 Elasticsearch 驗證欄位）。

---

### Task 1: 搬移 API，建立套件的設定與輸出

**Files:**
- Move: `sample-app-dotnet/{Program.cs,SampleApi.csproj,appsettings.json}` → `sample-app-dotnet/SampleApi/`（`git mv`；不搬的話，外層專案會把新專案的程式一起編譯）
- Create: `AppLogging.Hosting/{AppLogging.Hosting.csproj,AppLogExtensions.cs,AppLogSettings.cs}`、`AppLogging.Hosting.Tests/{AppLogging.Hosting.Tests.csproj,global.json,SettingsTests.cs,TestApp.cs}`
- Modify: `sample-app-dotnet/Dockerfile`、`docker-compose.dotnet.yml`、`elk-otel-stack.sln`

**Interfaces:**
- Produces:
  - `public static TBuilder AddAppLog<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder`
  - `internal sealed record AppLogSettings(string ServiceName, string Environment, Uri Endpoint, LogLevel MinimumLevel, string? BufferDirectory, Exception? BufferError)`，以及 `static AppLogSettings Load(IConfiguration configuration, string contentRoot)`
  - 測試輔助 `TestApp.Create(Action<WebApplicationBuilder>? configure = null)` → `(WebApplication App, List<LogRecord> Logs)`，使用 TestServer 與 `AddInMemoryExporter`，`Endpoint` 指向沒有服務的埠
  - Dockerfile 建置參數 `PROJECT`

- [ ] **Step 1: 寫失敗的測試 `SettingsTests`**

```csharp
// Missing_or_blank_service_name_stops_startup  [null, "", "  "]
var e = Assert.Throws<InvalidOperationException>(() => Load(("AppLog:ServiceName", value)));
Assert.Contains("AppLog:ServiceName", e.Message);

// Defaults
Assert.Equal(("development", new Uri("http://localhost:4318"), LogLevel.Information), (s.Environment, s.Endpoint, s.MinimumLevel));
Assert.Equal(Path.Combine(root, "App_Data", "log-buffer"), s.BufferDirectory);

// Unknown_environment_stops_startup: "docker"
Assert.Contains("development、staging、production", e.Message);

// Unwritable_buffer_does_not_stop_startup: BufferDirectory points below an existing *file*
Assert.Null(s.BufferDirectory); Assert.NotNull(s.BufferError);
// ...and an app started with it writes exactly one Warning containing "Log buffer directory is not writable"

// Buffer_is_private (skip on Windows)
Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(s.BufferDirectory!));

// Framework_info_logs_are_not_sent: after one request, no record with CategoryName starting "Microsoft." below Warning

// Starts_when_platform_is_unreachable: StartAsync and one request finish within 5 s
```

- [ ] **Step 2: 執行測試**，預期編譯失敗（`AppLogSettings` 不存在）。

- [ ] **Step 3: 實作 `AppLogSettings` 與 `AddAppLog`**
  - csproj 用 `<FrameworkReference Include="Microsoft.AspNetCore.App" />`，OpenTelemetry 套件為 `Extensions.Hosting`、`Exporter.OpenTelemetryProtocol`、`Instrumentation.AspNetCore`、`Instrumentation.Http`、`Instrumentation.Runtime`。加 `InternalsVisibleTo` 給測試專案。
  - 全部經由 `Services.AddOpenTelemetry().WithLogging/.WithTracing/.WithMetrics` 註冊，讓應用程式可用 `ConfigureOpenTelemetryTracerProvider` 等方法擴充。
  - OTLP 用 `HttpProtobuf`，端點為 `{Endpoint}/v1/logs`、`/v1/traces`、`/v1/metrics`。
  - 有暫存位置時，在 `builder.Configuration` 加入 `OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY=disk` 與 `OTEL_DOTNET_EXPERIMENTAL_OTLP_DISK_RETRY_DIRECTORY_PATH`。
  - 新建暫存目錄時權限設為 0700，因為 OpenTelemetry 之後的版本會拒絕他人可寫的目錄。以寫入再刪除一個檔案確認可寫。
  - Resource：`service.name`、`service.version`（進入點組件）、`deployment.environment`、`host.name`、`os.type`（`windows`、`linux` 或 `darwin`；不設的話 Collector 會一律填 `linux`）。
  - log 選項：`IncludeFormattedMessage = true`、`ParseStateValues = true`、`IncludeScopes = false`。
  - 只對 `OpenTelemetryLoggerProvider` 加過濾：預設為 `MinimumLevel`，`Microsoft` 與 `System` 至少 `Warning`。其他 log 輸出不受影響。

- [ ] **Step 4: 執行測試**，預期全部通過。

- [ ] **Step 5: 調整 Docker 與方案檔**
  - Dockerfile 的建置位置維持 `sample-app-dotnet`；`ARG PROJECT` 決定 publish 哪個專案，執行檔名稱用 `ENTRYPOINT ["sh","-c","exec dotnet $APP_DLL \"$@\"","--"]` 搭配 `ENV APP_DLL=${PROJECT}.dll`，讓背景程式能收到參數。
  - 建立 `/app/App_Data`，擁有者 `$APP_UID`，權限 0700。
  - compose 的 API 服務加上 `args: {PROJECT: SampleApi}`。方案檔更新 API 路徑，並加入兩個新專案。

- [ ] **Step 6: 確認搬移後的 API 仍可執行**

Run: `docker compose -f docker-compose.yml -f docker-compose.dotnet.yml build sample-dotnet-api`（雲端環境的建置參數見 `.claude/skills/verify/SKILL.md`），啟動後 `curl -sf localhost:8080/products`
Expected: 回傳三個商品。

- [ ] **Step 7: Commit** `Add shared logging package for .NET 11`

---

### Task 2: 請求欄位、請求紀錄與例外

**Files:**
- Create: `AppLogging.Hosting/{SharedFieldsProcessor.cs,RequestLogMiddleware.cs}`
- Modify: `AppLogging.Hosting/AppLogExtensions.cs`
- Test: `AppLogging.Hosting.Tests/{SharedFieldsTests.cs,RequestLogTests.cs}`

**Interfaces:**
- Consumes: `TestApp.Create`、`AddAppLog`
- Produces: `internal sealed class SharedFieldsProcessor : BaseProcessor<LogRecord>`；`RequestLogMiddleware` 由 `IStartupFilter` 自動掛在最外層，應用程式不用加程式碼

- [ ] **Step 1: 寫失敗的測試**

```csharp
// SharedFieldsTests
// Log_in_request_has_request_fields: GET /orders?card=1234, signed in as demo.user
Assert.Equal("GET", a["http.request.method"]); Assert.Equal("/orders", a["url.path"]);
Assert.Equal("demo.user", a["user.id"]); Assert.True(a.ContainsKey("client.address"));
Assert.DoesNotContain(a.Values, v => $"{v}".Contains("1234"));
// Anonymous_request_has_no_user_id
// Message_field_wins_over_shared_field: LogInformation("{url.path}", "/mine") -> "/mine", key appears once
// Only_app_scope_fields_are_sent: scope {app.order_id="A1", other="x"} -> app.order_id present; no other, RequestId, ConnectionId
// Log_outside_request_has_no_request_fields
// Work_that_outlives_its_request_can_log: Task.Run logs after the response completed -> one record, no exception

// RequestLogTests
// One_line_per_request
Assert.Equal("GET /orders responded 200 in", r.FormattedMessage![..27]);
Assert.Equal(200, a["http.response.status_code"]); Assert.IsType<double>(a["http.server.request.duration"]);
// Quiet_paths_are_not_logged: /health, /_blazor, /_blazor/negotiate, /_framework/blazor.web.js, a MapStaticAssets endpoint
// Unhandled_exception_is_logged_once [no handler, UseExceptionHandler("/Error"), developer page]
var error = Assert.Single(logs, r => r.Exception is not null);
Assert.Equal((LogLevel.Error, "Unhandled exception: boom"), (error.LogLevel, error.FormattedMessage));
Assert.Equal("/broken", Attr(error)["url.path"]); Assert.NotEqual(default, error.TraceId);
// ...and the request line of the same trace says 500 and /broken
// Client_disconnect_is_not_an_error: OperationCanceledException with RequestAborted -> no record at Error
```

- [ ] **Step 2: 執行測試**，預期新測試失敗。

- [ ] **Step 3: 實作**
  - `SharedFieldsProcessor` 用 `IHttpContextAccessor`。scope 欄位：把 `LoggerExternalScopeProvider` 註冊成單例 `IExternalScopeProvider`，在 processor 中列舉，只取 `app.` 開頭的（已實測可行）。processor 要比任何 exporter 先註冊。
  - 中介軟體在進入時記下原始路徑，放進 `HttpContext.Items` 供 processor 使用，所以轉到錯誤頁後 `url.path` 不變。
  - 未處理的例外有兩種來源：`_next` 丟出的（記錄後重新丟出），以及處理完後 `IExceptionHandlerFeature.Error` 裡的。
  - 對 `OpenTelemetryLoggerProvider` 關閉重複來源：`Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware`、`Microsoft.AspNetCore.Diagnostics.DeveloperExceptionPageMiddleware`、`Microsoft.AspNetCore.Server.Kestrel`（只關這一層，`Microsoft.AspNetCore.Server.Kestrel.` 以下維持 `Warning`）。
  - 例外由外層重新丟出時，請求紀錄的狀態碼記 500。
  - 靜態檔案以端點的 `StaticAssetDescriptor` 判斷，不要看副檔名。追蹤過濾 `/health`、`/_blazor`、`/_framework`。

- [ ] **Step 4: 執行測試**，預期全部通過。
- [ ] **Step 5: Commit** `Add shared request fields and request logging`

---

### Task 3: 背景工作

**Files:**
- Create: `AppLogging.Hosting/JobRunner.cs`
- Modify: `AppLogging.Hosting/AppLogExtensions.cs`
- Test: `AppLogging.Hosting.Tests/JobRunnerTests.cs`

**Interfaces:**
- Produces: `public sealed class JobRunner`（單例），`public Task RunAsync(string jobName, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)`；ActivitySource 名稱 `AppLogging.Hosting.Jobs`

- [ ] **Step 1: 寫失敗的測試 `JobRunnerTests`**

```csharp
// Success: the work logs once itself
Assert.Equal("succeeded", Attr(result)["app.job_result"]); Assert.IsType<double>(Attr(result)["app.job_duration"]);
Assert.All(logs, r => Assert.Equal("product-count", Attr(r)["app.job_name"]));
Assert.Single(logs.Select(r => r.TraceId).Distinct()); Assert.NotEqual(default, result.TraceId);
// Failure: original exception reaches the caller; one Error record with Exception set and app.job_result "failed"
// Shutdown: token canceled -> OperationCanceledException rethrown, app.job_result "canceled", LogLevel.Information
// Own_timeout_is_a_failure: OperationCanceledException while the passed token is not canceled -> "failed"
// Each_run_starts_a_new_trace: two runs inside one outer Activity -> two trace ids, neither the outer one; Activity.Current restored
```

- [ ] **Step 2: 執行測試**，預期失敗。
- [ ] **Step 3: 實作 `JobRunner`**：`app.job_name` 用 scope 帶入，工作中寫的所有 log 都會有。結果訊息為 `Job {app.job_name} {app.job_result} in {app.job_duration} s`，每個欄位只出現一次。
- [ ] **Step 4: 執行測試**，預期全部通過。
- [ ] **Step 5: Commit** `Add job runner for background work`

---

### Task 4: API 改用共用套件

**Files:**
- Modify: `SampleApi/{Program.cs,SampleApi.csproj}`、`docker-compose.dotnet.yml`
- Create: `scripts/check-dotnet-samples.sh`

**Interfaces:**
- Produces: `scripts/check-dotnet-samples.sh <service.name>...`，對每個服務檢查，任一失敗就以非 0 結束。讀取設定與查詢寫法沿用 `scripts/test-telemetry.sh`，每項最多等 60 秒

- [ ] **Step 1: 寫檢查腳本**。每個服務要通過：
  - `traces-apm*` 有該 `service.name` 的資料。
  - `logs-*.otel-*` 有 log，且 `service.version`、`deployment.environment`、`host.name`、`trace_id`、`severity_text` 都有值。
  - 最近 500 筆 log 中，類別（`scope.name`）不是 `Microsoft.*` 或 `System.*` 的，欄位名稱只能是 `app.*`、共同欄位表內的，或 `{OriginalFormat}`。違反時印出欄位名稱與類別。

- [ ] **Step 2: 對現有 API 執行**

Run: `for p in products products/99 slow error chain; do curl -s localhost:8080/$p; done; ./scripts/check-dotnet-samples.sh sample-dotnet-api`
Expected: FAIL，列出 `ProductId`、`Count` 等欄位。

- [ ] **Step 3: 改寫 API**
  - 以 `builder.AddAppLog()` 取代所有 OpenTelemetry 設定；用 `ConfigureOpenTelemetryTracerProvider`、`ConfigureOpenTelemetryMeterProvider` 加回自訂的來源與指標。移除 `ClearProviders()`。
  - 服務名稱改讀 `AppLog:ServiceName`，`appsettings.json` 預設 `sample-dotnet-api`。
  - 欄位改名：`Count`→`app.item_count`、`ProductId`→`app.product_id`（字串）、`ProductName`→`app.product_name`、`Price`→`app.price`、`DelayMs`→`app.delay_ms`、`ElapsedMs`→`app.elapsed_ms`、`ErrorType`→`app.error_type`、`ServiceName` 與 `Version`→從訊息移除。
  - 網址、回應與自訂指標名稱不變。
  - compose 環境變數改為 `AppLog__ServiceName`、`AppLog__Endpoint=http://otel-collector:4318`、`AppLog__Environment=development`。

- [ ] **Step 4: 重新建置並重跑 Step 2**，預期 PASS。
- [ ] **Step 5: Commit** `Move the .NET API sample to the shared logging package`

---

### Task 5: Razor Pages 網站

**Files:**
- Create: `SampleRazorPages/{SampleRazorPages.csproj,Program.cs,appsettings.json,ProductsClient.cs}`、`SampleRazorPages/Pages/{Index.cshtml,Index.cshtml.cs,Error.cshtml,_ViewImports.cshtml}`、`e2e/{package.json,browser-check.mjs}`
- Modify: `docker-compose.dotnet.yml`、`elk-otel-stack.sln`

**Interfaces:**
- Consumes: `AddAppLog`
- Produces:
  - 設定 `SampleApi:BaseUrl`（預設 `http://localhost:8080`）
  - 頁面元素 id，Blazor 沿用：`sign-in`、`sign-out`、`create-order`、`low-stock`、`find-products`、`fail`、`current-user`、`result`、`trace-id`
  - `node browser-check.mjs`，讀 `RAZOR_URL`、`BLAZOR_URL`（未設定就略過該網站）、`CHROME_PATH`，最後輸出一行 JSON，例如 `{"razor":{"createOrder":"<trace>","findProducts":"<trace>"}}`

- [ ] **Step 1: 寫失敗的瀏覽器檢查**：登入後 `current-user` 為 `demo.user`；「建立訂單」與「查詢商品」各顯示 32 位十六進位的 `trace-id`，且兩者不同；「查詢商品」結果含 `Laptop`；「例外」顯示錯誤頁；登出後為 `（未登入）`。使用 `playwright-core`，版本與本機預裝的 Playwright 相同。
- [ ] **Step 2: 執行** `RAZOR_URL=http://localhost:8091 CHROME_PATH=/opt/pw-browsers/chromium node browser-check.mjs`，預期連線失敗。
- [ ] **Step 3: 實作網站**
  - cookie 登入，按鈕直接登入為 `demo.user`。`UseExceptionHandler("/Error")`。`MapHealthChecks("/health")`。
  - log 與 .NET Framework 範例相同：`Order {app.order_id} created with {app.item_count} items`、`Product {app.product_id} is low on stock: {app.stock_left} left`；例外為 `InvalidOperationException("Payment gateway rejected the request")`。查詢商品記 `Found {app.item_count} products`。
  - compose 服務 `sample-dotnet-razorpages`，埠 `8091:8080`，healthcheck 與 API 相同。
- [ ] **Step 4: 重跑 Step 2**，預期通過。
- [ ] **Step 5: 確認資料**：`./scripts/check-dotnet-samples.sh sample-dotnet-razorpages` 通過；用 `findProducts` 的 trace 查 `logs-*.otel-*`，要同時有 `sample-dotnet-razorpages` 與 `sample-dotnet-api`。
- [ ] **Step 6: Commit** `Add Razor Pages sample`

---

### Task 6: Blazor 支援與網站

**Files:**
- Create: `AppLogging.Hosting/CircuitFields.cs`、`SampleBlazor/{SampleBlazor.csproj,Program.cs,appsettings.json,ProductsClient.cs}`、`SampleBlazor/Components/{App.razor,Routes.razor,_Imports.razor,Pages/Home.razor}`
- Modify: `AppLogging.Hosting/{AppLogExtensions.cs,SharedFieldsProcessor.cs}`、`e2e/browser-check.mjs`、`docker-compose.dotnet.yml`、`elk-otel-stack.sln`
- Test: `AppLogging.Hosting.Tests/CircuitFieldsTests.cs`

**Interfaces:**
- Produces: `internal sealed class CircuitFields : CircuitHandler`（scoped），內有 `static AsyncLocal<CircuitFields?> Current`、`string? Path`、`string? UserId`

- [ ] **Step 1: 寫失敗的套件測試 `CircuitFieldsTests`**

```csharp
// Circuit_wins_over_http_context: HttpContext path "/_blazor", CircuitFields.Current {Path="/orders", UserId="demo.user"}
Assert.Equal("/orders", a["url.path"]); Assert.Equal("demo.user", a["user.id"]);
Assert.False(a.ContainsKey("http.request.method")); Assert.False(a.ContainsKey("client.address"));
// Path_has_no_query_string: navigation manager at /orders?card=1 -> "/orders"
// Current_is_cleared_after_activity: after the inbound handler finishes, Current is null, also when it throws
```

- [ ] **Step 2: 執行測試**，預期失敗；**實作 `CircuitFields`**，再執行到通過。用 `CreateInboundActivityHandler` 在每次操作前設定 `Current`；帳號取自 `AuthenticationStateProvider`，頁面取自 `NavigationManager`。
- [ ] **Step 3: 訂閱 Blazor 的追蹤與指標**：來源 `Microsoft.AspNetCore.Components`、`Microsoft.AspNetCore.Components.Server.Circuits`；指標另加 `Microsoft.AspNetCore.Components.Lifecycle`。
- [ ] **Step 4: 在 `browser-check.mjs` 加入失敗的 Blazor 檢查**：與 Task 5 相同的操作，另加：按兩次「建立訂單」得到不同的 `trace-id`；按「例外」後出現 `#blazor-error-ui`。輸出 `blazor: {createOrder, createOrder2, findProducts}`。
- [ ] **Step 5: 實作網站**：`AddInteractiveServerRenderMode`。元素 id 與 log 內容同 Task 5。登入、登出是送到 `/sign-in`、`/sign-out` 的表單（含 antiforgery），不能放在按鈕事件裡。「查詢商品」要在 `await` 呼叫 API 之後才寫 log。compose 服務 `sample-dotnet-blazor`，埠 `8092:8080`。
- [ ] **Step 6: 執行瀏覽器檢查與** `./scripts/check-dotnet-samples.sh sample-dotnet-blazor`，預期通過。再查 `findProducts` 的 log：`url.path` 為 `/`、`user.id` 為 `demo.user`，且同一 trace 有 `sample-dotnet-api`。
- [ ] **Step 7: 實測例外**：查 `sample-dotnet-blazor` 中帶有 `Payment gateway rejected the request` 的 log。
  Expected: 只有一筆，等級 Error，`trace_id` 有值，且等於該次 `HandleEvent` 追蹤的編號。
  - 若超過一筆：保留 `Microsoft.AspNetCore.Components.Server.Circuits.CircuitHost` 的那筆，對 `OpenTelemetryLoggerProvider` 關閉重複的類別。
  - 若 `trace_id` 不對：以追蹤 processor 的 `OnStart` 把 `HandleEvent` 的 `ActivityContext` 記到 `CircuitFields.Current`，在 log 沒有 `Activity.Current` 時填入 `LogRecord.TraceId` 與 `SpanId`，並補一個套件測試。
- [ ] **Step 8: Commit** `Add Blazor support and sample`

---

### Task 7: 背景程式

**Files:**
- Create: `SampleWorker/{SampleWorker.csproj,Program.cs,appsettings.json,ProductCountJob.cs,ProductCountService.cs}`
- Modify: `docker-compose.dotnet.yml`、`elk-otel-stack.sln`

**Interfaces:**
- Consumes: `JobRunner.RunAsync`
- Produces: 無參數為常駐；`product-count` 為單次；`product-count --fail` 模擬失敗。設定 `Worker:IntervalSeconds`，預設 30。compose 服務 `sample-dotnet-worker`；`sample-dotnet-job` 放在 profile `jobs`

- [ ] **Step 1: 實作**：`ProductCountJob` 讀取 API 的 `/products`，記 `Found {app.item_count} products`；常駐與單次共用。常駐的單次失敗由 `ProductCountService` 接住後繼續。`--fail` 丟出 `InvalidOperationException("Simulated job failure")`。單次執行必須先釋放 host 再回傳結束代碼，否則最後的 log 會遺失。
- [ ] **Step 2: 驗證單次執行**

```bash
docker compose -f docker-compose.yml -f docker-compose.dotnet.yml run --rm sample-dotnet-job product-count; echo "exit $?"
docker compose -f docker-compose.yml -f docker-compose.dotnet.yml run --rm sample-dotnet-job product-count --fail; echo "exit $?"
```

Expected: `exit 0`、`exit 1`；Elasticsearch 有 `app.job_result` 為 `succeeded` 與 `failed` 的 log 各一筆，兩者 `trace_id` 不同。

- [ ] **Step 3: 驗證常駐**：停止 API 兩個週期再啟動。預期容器沒有重啟（`docker inspect -f '{{.RestartCount}}'` 為 0），log 先有 `failed`，之後恢復 `succeeded`。
- [ ] **Step 4:** `./scripts/check-dotnet-samples.sh sample-dotnet-worker sample-dotnet-job`，預期通過。
- [ ] **Step 5: Commit** `Add background worker sample`

---

### Task 8: CI 與文件

**Files:**
- Modify: `.github/workflows/ci.yml`、`README.md`、`sample-app-netframework/README.md`、`.claude/skills/verify/SKILL.md`
- Create: `sample-app-dotnet/README.md`、`scripts/check-outage.sh`

**Interfaces:**
- Consumes: 前面各 Task 的腳本與服務

- [ ] **Step 1: 寫 `scripts/check-outage.sh`**：停止 `otel-collector` 30 秒並記下起訖時間，重新啟動後最多等 150 秒，直到找到 `sample-dotnet-worker` 時間落在停機區間內的 log。常駐週期用 `Worker__IntervalSeconds=5` 縮短。在本機執行，預期通過。
- [ ] **Step 2: 更新 CI**
  - 新增 `dotnet-package` job：`actions/setup-dotnet` 安裝 11.0.x，在測試專案目錄執行 `dotnet test`。
  - `stack` job：啟動後執行單次工作（成功與失敗，檢查結束代碼）、瀏覽器檢查（用 runner 內建的 Chrome）、五個服務的 `check-dotnet-samples.sh`、跨服務 `trace.id` 檢查，最後執行 `check-outage.sh`。
  - `timeout-minutes` 改為 35。現有檢查保留；`shellcheck` 會自動涵蓋新腳本。
- [ ] **Step 3: 寫文件**
  - `sample-app-dotnet/README.md`：各範例的網址與啟動指令、接入步驟（網站、Blazor、背景程式各一段最短範例）、設定表、共同欄位連結、已知限制（規格列出的兩項，加上 Blazor 按鈕操作沒有 `client.address`、請求方法與狀態碼）。
  - 主 `README.md`：更新目錄結構、「.NET」整合範例改用 `AddAppLog()`、列出新網址。
  - `sample-app-netframework/README.md`：欄位表加入 `app.job_name`、`app.job_result`、`app.job_duration`，註明只有背景工作才有。
  - verify 技能：補上新服務與三個檢查腳本。
- [ ] **Step 4: 從零完整跑一次**：`docker compose down -v` 後，依 CI 的順序執行全部檢查，預期全部通過。`shellcheck --severity=warning --exclude=SC1090,SC1091,SC2148 scripts/*.sh` 無輸出。
- [ ] **Step 5: Commit** `Check the .NET samples in CI and document them`
