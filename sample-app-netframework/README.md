# .NET Framework 4.8.1 範例：把 log 送進平台

| 專案 | 用途 |
|------|------|
| `AppLogging` | 各系統共用的套件，負責送 log 並自動帶入共同欄位 |
| `AppLogging.Mvc` | MVC 系統另外加入的套件，記錄被錯誤頁攔下的例外 |
| `SampleWeb` | 範例網站，含一個 Web Forms 頁面和一個 Web API |
| `SampleMvc` | MVC 5 範例網站 |

## 執行範例

1. 啟動平台：`.\scripts\start.ps1`
2. 用 Visual Studio 開啟 `SampleNetFramework.sln`，將 `SampleWeb` 或 `SampleMvc` 設為起始專案，按 F5
3. 在 http://localhost:8090（`SampleWeb`）或 http://localhost:8091（`SampleMvc`）按各個按鈕
4. 到 Kibana 的 Discover，選 `logs-*`，查詢 `service.name : "sample-netframework-web"` 或 `service.name : "sample-netframework-mvc"`

頁面會顯示該次操作的 `trace.id`，用它可以查出同一個請求的所有 log。

## 接入自己的系統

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

## 共同欄位

採用 [OpenTelemetry 標準命名](https://opentelemetry.io/docs/specs/semconv/)。

| 欄位 | 內容 | 來源 |
|------|------|------|
| `service.name`、`deployment.environment` | 系統名稱、環境 | `Web.config` |
| `service.version`、`host.name` | 版本、主機 | 自動（版本取自網站組件） |
| `log.level`、`message` | 等級、訊息 | 寫 log 時 |
| `exception.type`、`exception.message`、`exception.stacktrace` | 例外 | 寫 log 時傳入例外；未處理的例外自動記錄 |
| `trace.id` | 同一個請求共用的編號 | 自動 |
| `http.request.method`、`url.path`、`client.address` | 請求，不含網址參數 | 自動 |
| `http.response.status_code`、`http.server.request.duration` | 結果與秒數 | 自動，每個請求結束時記一筆 |
| `user.id` | 登入帳號 | 自動 |
| `app.*` | 業務資料，例如 `app.order_id` | 各系統自訂 |

規則：

- 自訂欄位一律以 `app.` 開頭。同名欄位在所有系統的型別要相同，編號一律用字串。
- 不要記錄密碼、表單內容或 ViewState。

## 平台連不上時

log 會先寫入暫存位置，約每 60 秒重試，連上後自動補送，並保留原本的時間。這項功能在 OpenTelemetry 仍屬實驗性質。

## 已知限制

- 圖片等靜態檔案，以及不存在且沒有副檔名的網址（例如 `/api/nothing`），不會有請求 log。MVC 路由涵蓋的網址則會有。
- 用 `ConfigureAwait(false)` 或另開執行緒後寫的 log，不會帶入請求與使用者欄位。
