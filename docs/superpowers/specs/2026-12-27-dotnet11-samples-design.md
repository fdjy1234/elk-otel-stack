# .NET 11 範例專案設計

狀態：待確認

標示「（代定）」的是設計者代為決定、尚未經需求方確認的項目。

## 目的

讓公司開發人員照著範例，把 .NET 11 的網站和背景程式接上平台，並和 .NET Framework 4.8.1 的系統用同一套欄位查詢。

「給各系統開發人員接入用」是從現有的 .NET Framework 範例推測的。「.NET 11 的系統有網站也有背景程式」是需求方確認的。

## 目標

- 接入一個系統只需要：參考一個套件、設定系統名稱、啟動時加一行。
- 新舊系統的共同欄位名稱與意義相同。
- 每個請求、每次 Blazor 操作、每次背景執行，都能用一個 `trace.id` 查出所有相關 log。
- 所有範例都能用 Docker 啟動，並由 CI 驗證資料確實存入 Elasticsearch。

## 不做

- 不修改 .NET Framework 範例的程式。
- 不做 gRPC、桌面程式、訊息佇列、真實資料庫的範例。
- 不做 Blazor WebAssembly：程式在瀏覽器執行，需要另外開放平台給使用者的電腦連線（代定）。
- 不發佈到 NuGet；和 .NET Framework 範例一樣用專案參考。
- 不把登入帳號從網站傳給 API；兩邊的 log 用 `trace.id` 串接。

## 失敗的樣子

- 平台停機或暫存位置不可寫，導致應用程式無法啟動或變慢。
- 欄位看起來有值，但內容是錯的，例如 Blazor 操作的 `url.path` 變成連線用的 `/_blazor`。
- 開發人員必須懂 OpenTelemetry 才能接入。

## 考慮過的做法

| 做法 | 取捨 |
|------|------|
| **A. 一個 .NET 11 套件，網站和背景程式共用（需求方選定）** | 接入最簡單。背景程式的主機也要有 ASP.NET Core 執行環境 |
| B. 拆成核心與網站兩個套件 | 背景程式較輕，但要維護兩個版本，也可能裝錯 |
| C. 擴充現有套件，同時支援新舊版 | 欄位只定義一次，但幾乎每個檔案都要分兩套寫，也會動到只能在 Windows 執行測試的範例 |

## 專案

需求方指定要有 Razor Pages 和 Blazor 兩個網站，以及背景程式。

```
sample-app-dotnet/
├── README.md               # 執行方式與接入步驟
├── Dockerfile              # 四個程式共用，以建置參數指定專案
├── AppLogging.Hosting/     # 共用套件
├── AppLogging.Hosting.Tests/
├── SampleApi/              # 現有 API，從上一層移入
├── SampleRazorPages/
├── SampleBlazor/
└── SampleWorker/
```

| 專案 | 服務名稱 | 主機埠 |
|------|----------|--------|
| SampleApi | `sample-dotnet-api`（不變） | 8080（不變） |
| SampleRazorPages | `sample-dotnet-razorpages` | 8093 |
| SampleBlazor | `sample-dotnet-blazor` | 8092 |
| SampleWorker 常駐 | `sample-dotnet-worker` | 無 |
| SampleWorker 單次 | `sample-dotnet-job` | 無 |

全部放進現有的 `docker-compose.dotnet.yml`，並更新 `elk-otel-stack.sln`。單次工作放在 compose profile，不會隨 `up` 啟動。

### 共用套件

`builder.AddAppLog()` 同時適用於網站與背景程式。設定名稱和 .NET Framework 套件相同，放在 `appsettings.json` 的 `AppLog` 區段，也可用環境變數（例如 `AppLog__ServiceName`）覆寫：

| 名稱 | 預設值 |
|------|--------|
| `ServiceName` | 無，**必填**；沒設定就在啟動時報錯 |
| `Environment` | `development`；可用 `development`、`staging`、`production` |
| `Endpoint` | `http://localhost:4318`（OTLP HTTP） |
| `MinimumLevel` | `Information` |
| `BufferDirectory` | 應用程式目錄下的 `App_Data/log-buffer` |

行為：

- **共同欄位**：以 `sample-app-netframework/README.md` 的「共同欄位」表為準，新的 README 連到該表，不另抄一份。`url.path` 不含網址參數。
- **網頁請求**：每個請求結束時記一筆，含狀態碼與秒數。`/health`、`/health/live`、`/health/ready`、靜態檔案、`/_blazor`、`/_framework` 不記。
- **未處理的例外**：只記一筆，等級為 Error，並帶有該請求的 `trace.id`；ASP.NET Core 自己的重複紀錄不送出。
- **範圍（scope）欄位**：只送出 `app.` 開頭的，不送 ASP.NET Core 自動加入的 `RequestId`、`ConnectionId` 等。
- **平台連不上**：先寫入暫存位置，之後補送。暫存位置不可寫時，照常啟動並記一筆警告。
- **追蹤與指標**：包含 ASP.NET Core、HttpClient、執行環境與 Blazor。系統可再加入自己的追蹤來源與指標。
- **背景工作**：提供一個方法包住一次執行。它會開始新的追蹤，結束時記一筆結果，失敗時記錄例外後再丟出。
- **結束時**：正常停止會送出尚未送出的資料。

背景工作在共同欄位外新增三個欄位（代定）：`app.job_name`、`app.job_result`（`succeeded`、`failed` 或 `canceled`）、`app.job_duration`（秒）。

### Razor Pages 網站

一個頁面，功能對應 .NET Framework 範例：建立訂單、庫存警告、未處理的例外、登入與登出，另加「查詢商品」呼叫 SampleApi。每次操作後顯示 `trace.id`。登入是示範用，按鈕直接登入為 `demo.user`，不需密碼。

### Blazor 網站

操作與 Razor Pages 網站相同，方便對照。採伺服器端互動模式（代定）。

- .NET 11 的每次元件事件會自成一筆追蹤，並以連結指回所屬連線。套件要訂閱 `Microsoft.AspNetCore.Components` 與 `Microsoft.AspNetCore.Components.Server.Circuits`，否則按鈕操作沒有自己的 `trace.id`。
- 按鈕操作沒有對應的網頁請求。套件用 `CircuitHandler` 取得目前頁面與登入帳號，填入 `url.path` 與 `user.id`，優先於 `HttpContext`。這類 log 不含 `http.request.method` 和狀態碼。
- `client.address` 在按鈕操作時不提供（代定）。
- 登入與登出用一般表單送出，因為長連線中不能設定 cookie。

### 背景程式

- **常駐**：每 30 秒向 SampleApi 讀取商品並記錄數量。單次失敗只記錄，不會讓服務停止。
- **單次**：由排程啟動，做同樣的事後結束；成功的結束代碼為 0，失敗為 1。提供參數模擬失敗。

### 現有 API

改用共用套件。網址、回應內容和自訂指標不變。log 欄位改成共同規則，例如 `ProductId` 改為 `app.product_id`，編號用字串。

`docker-compose.dotnet.yml` 的 `OTEL_SERVICE_NAME`、`OTEL_EXPORTER_OTLP_ENDPOINT`、`DEPLOYMENT_ENV` 改為 `AppLog__*`。環境值 `docker` 不在允許範圍，改為 `development`。

## 驗證

**套件測試**（不需平台）：必填設定、欄位內容、例外只記一筆、scope 欄位過濾、暫存位置不可寫仍能啟動、背景工作成功與失敗。

**CI 的完整平台測試**，資料要能從 Elasticsearch 查到：

1. 五個服務都有 log 和追蹤，且帶有必要的共同欄位。
2. 應用程式自己寫的 log，欄位都在共同欄位表內或以 `app.` 開頭。`Microsoft.*` 與 `System.*` 類別的 log 不檢查。
3. Razor Pages 的「查詢商品」與 API 的 log 有相同的 `trace.id`。
4. 用無頭瀏覽器操作 Blazor：登入後按按鈕，log 有 `user.id = demo.user`、正確的 `url.path`，且兩次按鈕的 `trace.id` 不同。
5. 單次工作結束後，最後一筆 log 已存入；模擬失敗時結束代碼為 1。
6. 平台停止再恢復後，常駐服務停機期間的 log 有補送。

現有的 Python、.NET API 和容器 log 檢查保留。

## 文件

- `sample-app-dotnet/README.md`：執行方式、接入步驟、已知限制。
- 主 README：更新目錄、範例啟動方式和 .NET 整合範例，改用共用套件。
- .NET Framework README 的共同欄位表：補上三個背景工作欄位（只改文件）。

已知限制要寫明：單次工作若在平台停機時執行，暫存的 log 要到下次在同一主機、用同一暫存位置執行，而且程式結束前呼叫 `SendBufferedLogsAsync`（最多等 70 秒）時才補送；容器刪除時，未掛載磁碟區的暫存 log 會遺失。

## 交給實作者決定

- 攔截例外、過濾 scope 的實作方式，只要符合上述行為。
- 按鈕文字、頁面排版，沿用 .NET Framework 範例的簡單樣式即可。
- CI 使用的瀏覽器工具。
- Blazor 未處理的例外由哪一層記錄。要先實測當下的 `trace.id` 是否仍是該次操作；若不是，套件要補上。
