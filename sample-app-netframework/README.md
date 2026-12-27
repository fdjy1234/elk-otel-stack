# .NET Framework 4.8.1 範例：把 log 送進平台

| 專案 | 用途 |
|------|------|
| `AppLogging` | 各系統共用的套件，負責送 log 並自動帶入共同欄位 |
| `AppLogging.Mvc` | MVC 系統另外加入的套件，記錄被錯誤頁攔下的例外 |
| `SampleWeb` | 範例網站，含一個 Web Forms 頁面和一個 Web API |
| `SampleMvc` | MVC 5 範例網站 |
| `SampleWorker` | 背景程式範例，可當 Windows 服務常駐，也可由工作排程器執行 |

## 執行範例

1. 啟動平台：`.\scripts\start.ps1`
2. 用 Visual Studio 開啟 `SampleNetFramework.sln`，將 `SampleWeb` 或 `SampleMvc` 設為起始專案，按 F5
3. 在 http://localhost:8090（`SampleWeb`）或 http://localhost:8091（`SampleMvc`）按各個按鈕
4. 依下方「在 Kibana 查看 log」確認結果

頁面會顯示該次操作的 `trace.id`，用它可以查出同一個請求的所有 log。

背景程式範例將 `SampleWorker` 設為起始專案，按 F5 就會在主控台視窗執行，系統名稱是 `sample-netframework-worker`。

## 在 Kibana 查看 log

1. 開啟 http://localhost:5601 ，用帳號 `elastic` 登入，密碼是 `.env.local`（沒有這個檔案時是 `.env`）的 `ELASTIC_PASSWORD`
2. 按左上角的選單，選 Discover
3. 如果看到 `FROM logs*…` 的語法，按右上方的 **Switch to Classic**
4. 在查詢列輸入以下內容，按 Enter：

   ```
   service.name : sample-netframework*
   ```

5. 在左側搜尋 `log.level` 和 `message`，按欄位右邊的加號，表格就只顯示這些欄位

log 送出後約 15 到 25 秒才查得到。沒有結果時，按 Refresh，或把時間範圍從預設的 15 分鐘拉長。

| 想找的內容 | 查詢 |
|------|------|
| 錯誤 | `log.level : ("Error" or "Critical")` |
| 同一次操作的所有 log | `trace.id : "編號"` |
| 某位使用者 | `user.id : "demo.user"` |
| 失敗的背景工作 | `app.job_result : "failed"` |

## 接入網站

需要 .NET Framework 4.8.1 與 IIS 整合式管線。

1. 參考 `AppLogging` 專案。MVC 系統另外參考 `AppLogging.Mvc`。
2. 在 `Web.config` 的 `appSettings` 加入設定：

   | 名稱 | 說明 | 預設值 |
   |------|------|--------|
   | `AppLog:ServiceName` | 系統名稱，**必填** | |
   | `AppLog:Environment` | `development`、`staging` 或 `production` | `development` |
   | `AppLog:Endpoint` | 平台位址 | `http://localhost:4318` |
   | `AppLog:MinimumLevel` | 低於此等級的 log 不送出 | `Information` |
   | `AppLog:BufferDirectory` | 平台連不上時的暫存位置 | `~/App_Data/log-buffer` |

3. 在 `Global.asax.cs` 的 `Application_Start` 第一行呼叫 `AppLog.Start();`。有 Web API 的系統，另外在設定中呼叫 `config.UseAppLog();`。MVC 系統另外呼叫 `GlobalFilters.Filters.UseAppLog();`，否則 `HandleErrorAttribute` 攔下的例外不會有 log。
4. 建置後，將 `bin\<專案>.dll.config` 的 `<runtime>` 區段複製到 `Web.config`。專案檔要有 `AutoGenerateBindingRedirects` 和 `GenerateBindingRedirectsOutputType`，寫法見 `SampleWeb.csproj`。
5. 讓應用程式集區的帳號可以寫入暫存位置，其他帳號不可寫入。

寫 log：

```csharp
private static readonly ILogger Log = AppLog.For<OrderPage>();

Log.LogInformation("Order {app.order_id} created with {app.item_count} items", orderId, count);
```

## 接入背景程式

1. 參考 `AppLogging` 專案，在 `App.config` 加入同樣的 `AppLog:` 設定。`~` 代表程式所在的資料夾。
2. 在 `Main` 開頭呼叫 `AppLog.Start();`，結束前呼叫 `AppLog.Stop();`。沒有呼叫 `Stop` 會遺失最後幾秒的 log。
3. 每一次執行用 `AppLog.RunJob` 包起來：

   ```csharp
   bool succeeded = AppLog.RunJob("sync-orders", OrderJobs.SyncOrders);
   ```

   它會記錄開始、結束、秒數與例外，並讓這次執行的所有 log 有相同的 `trace.id` 和 `app.job_name`。工作丟出例外時回傳 `false`，不會中斷程式。

### 常駐服務

以系統管理員身分開啟 PowerShell 安裝，再到「服務」將登入帳號改為權限較小的帳號，並讓它可以寫入暫存位置：

```powershell
New-Service -Name SampleWorker -BinaryPathName '"C:\Apps\SampleWorker\SampleWorker.exe"' -StartupType Automatic
```

停止服務時會等目前這次執行完成。工作若超過 30 秒，要自行加上中途停止的檢查。

### 排程

在工作排程器建立工作，程式填 `SampleWorker.exe`，引數填 `run-once`。成功的結束代碼是 0，失敗是 1。`run-once import-prices` 可以試出失敗的情況。

排程程式結束前要改用 `AppLog.Stop(sendBuffered: true);`。平台曾經連不上時，下一次執行會多留最多 70 秒補送先前的 log；沒有這個參數，那些 log 不會補送。

### 找出失敗或沒有執行的工作

- 失敗：`app.job_result : "failed"`
- 沒有執行：查 `app.job_name : "sync-orders"`，看最後一筆的時間

## 共同欄位

採用 [OpenTelemetry 標準命名](https://opentelemetry.io/docs/specs/semconv/)。

| 欄位 | 內容 | 來源 |
|------|------|------|
| `service.name`、`deployment.environment` | 系統名稱、環境 | `Web.config` 或 `App.config` |
| `service.version`、`host.name` | 版本、主機 | 自動（版本取自網站或程式的組件） |
| `log.level`、`message` | 等級、訊息 | 寫 log 時 |
| `exception.type`、`exception.message`、`exception.stacktrace` | 例外 | 寫 log 時傳入例外；未處理的例外自動記錄 |
| `trace.id` | 同一個請求或同一次工作共用的編號 | 自動 |
| `http.request.method`、`url.path`、`client.address` | 請求，不含網址參數 | 自動 |
| `http.response.status_code`、`http.server.request.duration` | 結果與秒數 | 自動，每個請求結束時記一筆 |
| `user.id` | 登入帳號 | 自動 |
| `app.job_name`、`app.job_result`、`app.job_duration` | 工作名稱、結果（`succeeded`、`failed`，`canceled` 只有 .NET 11）、秒數 | 只有背景工作才有：`AppLog.RunJob`；.NET 11 用 [`JobRunner`](../sample-app-dotnet/README.md#背景程式) |
| `app.*` | 業務資料，例如 `app.order_id` | 各系統自訂 |

規則：

- 自訂欄位一律以 `app.` 開頭。同名欄位在所有系統的型別要相同，編號一律用字串。
- 不要記錄密碼、表單內容或 ViewState。

## 平台連不上時

log 會先寫入暫存位置，約每 60 秒重試，連上後自動補送，並保留原本的時間。暫存依平台位址分開存放，更改 `AppLog:Endpoint` 後，舊位址留下的 log 不會補送。這項功能在 OpenTelemetry 仍屬實驗性質。

## 已知限制

- 圖片等靜態檔案，以及不存在且沒有副檔名的網址（例如 `/api/nothing`），不會有請求 log。MVC 路由涵蓋的網址則會有。
- 用 `ConfigureAwait(false)` 或另開執行緒後寫的 log，不會帶入請求與使用者欄位。
