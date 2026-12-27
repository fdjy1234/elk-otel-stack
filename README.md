# Enterprise ELK + OpenTelemetry Stack

企業級 ELK (Elasticsearch, Logstash, Kibana) 可觀測性平台，原生支援 OpenTelemetry 協定。

## 架構概覽

```
應用程式 (OTLP SDK) ──► OTEL Collector ──┬─ traces ────────► APM Server ──┐
                        :4317 / :4318    └─ metrics、logs ────────────────┤
                                                                          ▼
Docker 容器日誌 ──► Filebeat ──► Logstash :5044 ──────────────────► Elasticsearch ──► Kibana
Syslog ───────────────────────► Logstash :5000 (TCP/UDP) ─────────►     :9200          :5601
JSON over HTTP ───────────────► Logstash :8081 ───────────────────►
```

| 元件 | 版本 |
|------|------|
| Elasticsearch / Kibana / Logstash / Filebeat / APM Server | 9.6.0 |
| OpenTelemetry Collector (contrib) | 0.167.0 |
| Python 範例 | Python 3.15、OpenTelemetry 1.46.2 |
| .NET 範例 | .NET 11、OpenTelemetry 1.22.0 |

## 快速開始

### 前置需求

- Docker Engine 24.0+
- Docker Compose V2
- 至少 4GB 可用 RAM
- Linux: `vm.max_map_count >= 262144`

### 1. 複製專案

```bash
git clone <repository-url>
cd elk-otel-stack
```

### 2. 設定環境變數

```bash
cp .env .env.local
# 編輯 .env.local 修改密碼和設定（此檔不會進 git）
```

`scripts/` 內的腳本會自動套用 `.env.local`。值不要加引號，也不要含 `$`。
直接執行 `docker compose` 時，需先讓它讀取同樣的檔案：

```bash
export COMPOSE_ENV_FILES=.env,.env.local
```

**重要安全事項**: 請務必在**第一次啟動前**修改預設值（`ELASTIC_PASSWORD` 只在資料卷首次建立時生效）：
- `ELASTIC_PASSWORD` - Elasticsearch 管理員密碼
- `KIBANA_SYSTEM_PASSWORD` - Kibana 系統帳號密碼
- `KIBANA_ENCRYPTION_KEY` - Kibana 加密金鑰（至少 32 字元）
- `APM_SECRET_TOKEN` - OTEL Collector 連線 APM Server 的權杖

### 3. 啟動服務

**Linux/macOS:**
```bash
./scripts/start.sh
```

**Windows (PowerShell):**
```powershell
.\scripts\start.ps1
```

**或直接使用 Docker Compose:**
```bash
docker compose up -d --wait
```

啟動腳本會等到所有服務健康才回報成功，否則以錯誤碼結束。

### 4. 健康檢查

**Linux/macOS:**
```bash
./scripts/health-check.sh
```

**Windows (PowerShell):**
```powershell
.\scripts\health-check.ps1
```

### 5. 驗證 OpenTelemetry

```bash
./scripts/test-telemetry.sh
```

會送出一筆 trace、metric、log，並確認三者都已存入 Elasticsearch。

## 服務端點

| 服務 | 端點 | 說明 |
|------|------|------|
| Elasticsearch | http://localhost:9200 | 搜尋引擎 API |
| Kibana | http://localhost:5601 | 視覺化儀表板 |
| OTEL Collector (gRPC) | localhost:4317 | OTLP gRPC 接收端 |
| OTEL Collector (HTTP) | http://localhost:4318 | OTLP HTTP 接收端 |
| Logstash (Beats) | localhost:5044 | Beats 輸入端 |
| Logstash (TCP/UDP) | localhost:5000 | Syslog 輸入端 |
| Logstash (JSON) | http://localhost:8081 | JSON over HTTP 輸入端 |
| OTEL Health | http://localhost:13133 | 健康檢查 |
| OTEL zPages | http://localhost:55679 | 除錯 UI |

## 目錄結構

```
elk-otel-stack/
├── docker-compose.yml            # 主要 Docker Compose 設定
├── docker-compose.sample.yml     # Python 範例 (overlay)
├── docker-compose.dotnet.yml     # .NET 範例 (overlay)
├── .env                          # 環境變數
├── .gitignore
├── elasticsearch/
│   ├── setup.sh                  # 一次性初始化 (密碼、ILM)
│   └── config/
│       └── elasticsearch.yml     # ES 設定
├── apm-server/
│   └── config/
│       └── apm-server.yml        # APM Server 設定
├── logstash/
│   ├── config/
│   │   ├── logstash.yml          # Logstash 設定
│   │   └── pipelines.yml         # Pipeline 設定
│   └── pipeline/
│       ├── 01-beats-input.conf   # Beats 輸入 pipeline
│       ├── 02-syslog-input.conf  # Syslog 輸入 pipeline
│       └── 03-json-input.conf    # JSON/HTTP 輸入 pipeline
├── kibana/
│   └── config/
│       └── kibana.yml            # Kibana 設定
├── otel-collector/
│   └── otel-collector-config.yaml # OTEL Collector 設定
├── filebeat/
│   └── config/
│       └── filebeat.yml          # Filebeat 設定
├── sample-app/
│   ├── app.py                    # Python 範例應用
│   ├── requirements.txt
│   └── Dockerfile
├── sample-app-dotnet/            # .NET 11 範例與共用 log 套件
│   ├── AppLogging.Hosting/       # 共用套件
│   ├── AppLogging.Hosting.Tests/
│   ├── SampleApi/
│   ├── SampleRazorPages/
│   ├── SampleBlazor/
│   ├── SampleWorker/             # 背景程式
│   ├── e2e/                      # 用瀏覽器操作兩個網站
│   └── Dockerfile
├── sample-app-netframework/      # .NET Framework 4.8.1 範例
├── scripts/
│   ├── load-env.sh / .ps1       # 讀取 .env 與 .env.local
│   ├── start.sh / start.ps1     # 啟動腳本
│   ├── stop.sh                  # 停止腳本
│   ├── health-check.sh / .ps1   # 健康檢查
│   ├── test-telemetry.sh        # 測試遙測資料
│   ├── check-dotnet-*.sh        # 驗證 .NET 範例的資料
│   └── check-outage.sh          # 驗證停機期間的 log 有補送
└── docs/
    └── architecture.md           # 架構文件
```

## 應用程式整合

### Python (OTLP gRPC)

```python
from opentelemetry import trace
from opentelemetry.sdk.trace import TracerProvider
from opentelemetry.sdk.trace.export import BatchSpanProcessor
from opentelemetry.exporter.otlp.proto.grpc.trace_exporter import OTLPSpanExporter
from opentelemetry.sdk.resources import Resource, SERVICE_NAME

resource = Resource.create({SERVICE_NAME: "my-service"})
provider = TracerProvider(resource=resource)
exporter = OTLPSpanExporter(endpoint="localhost:4317", insecure=True)
provider.add_span_processor(BatchSpanProcessor(exporter))
trace.set_tracer_provider(provider)

tracer = trace.get_tracer(__name__)
with tracer.start_as_current_span("my-operation"):
    # your code here
    pass
```

### .NET 11 (OTLP HTTP)

參考共用套件 `sample-app-dotnet/AppLogging.Hosting`，不需要先認識 OpenTelemetry：

```csharp
using AppLogging.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.AddAppLog(); // log、追蹤、指標和共同欄位
var app = builder.Build();
app.Run();
```

```json
{ "AppLog": { "ServiceName": "my-dotnet-service", "Endpoint": "http://localhost:4318" } }
```

網站、Blazor、背景程式的步驟見 [sample-app-dotnet](sample-app-dotnet/README.md)。

### Java (OTLP - auto instrumentation)

```bash
# Download the Java agent
curl -L -o opentelemetry-javaagent.jar \
  https://github.com/open-telemetry/opentelemetry-java-instrumentation/releases/latest/download/opentelemetry-javaagent.jar

# Run your application with the agent
java -javaagent:opentelemetry-javaagent.jar \
  -Dotel.service.name=my-java-service \
  -Dotel.exporter.otlp.endpoint=http://localhost:4317 \
  -jar myapp.jar
```

### Node.js (OTLP HTTP)

```javascript
// Install: @opentelemetry/sdk-node @opentelemetry/exporter-trace-otlp-http
const { NodeSDK } = require('@opentelemetry/sdk-node');
const { OTLPTraceExporter } = require('@opentelemetry/exporter-trace-otlp-http');

const sdk = new NodeSDK({
  serviceName: 'my-node-service',
  traceExporter: new OTLPTraceExporter({
    url: 'http://localhost:4318/v1/traces',
  }),
});
sdk.start();
```

## 運行範例應用

```bash
# Python
docker compose -f docker-compose.yml -f docker-compose.sample.yml up -d --build
# .NET 11
docker compose -f docker-compose.yml -f docker-compose.dotnet.yml up -d --build
```

| .NET 11 範例 | 網址 |
|--------------|------|
| Razor Pages 網站 | http://localhost:8091 |
| Blazor 網站 | http://localhost:8092 |
| API | http://localhost:8080 |

背景程式沒有網址；單次工作的執行方式見 [sample-app-dotnet](sample-app-dotnet/README.md)。

在 Kibana 的 Observability > APM 可看到服務與 traces。

.NET Framework 4.8.1（Web Forms、Web API、MVC 與背景程式）的範例與接入步驟，見 [sample-app-netframework](sample-app-netframework/README.md)。

## 資料存放位置

| 資料 | Data stream |
|------|-------------|
| Traces | `traces-apm-default` |
| APM 彙總與錯誤 | `metrics-apm.*`、`logs-apm.*` |
| 應用程式 metrics / logs | `metrics-generic.otel-default`、`logs-generic.otel-default` |
| 主機 / Collector metrics | `metrics-hostmetricsreceiver.otel-default`、`metrics-prometheusreceiver.otel-default` |
| 容器日誌 / Syslog / JSON | `logs-beats-default`、`logs-syslog-default`、`logs-application-default` |

## 資料保留策略 (ILM)

透過 Index Lifecycle Management 自動管理資料生命週期：

| 階段 | 保留時間 | 動作 |
|------|----------|------|
| Hot | 7 天 | 自動 rollover (50GB 或 7 天) |
| Warm | 30 天 | shrink + force merge |
| Delete | 90 天 | 自動刪除 |

套用於所有 `logs-*`、`metrics-*`、`traces-*` data stream。Warm 與 Delete 的天數從 rollover 起算。
可在 `.env` 或 `.env.local` 中調整，重新執行啟動腳本即生效：
```
ILM_HOT_DAYS=7
ILM_WARM_DAYS=30
ILM_DELETE_DAYS=90
```

## 生產環境建議

### 安全性
- [ ] 修改所有預設密碼
- [ ] 啟用 TLS/SSL (Elasticsearch, Kibana, OTEL Collector)
- [ ] 設定防火牆規則，限制端口訪問
- [ ] 使用 Docker secrets 管理密碼
- [ ] 啟用 RBAC 角色控管

### 高可用性
- [ ] Elasticsearch 部署 3+ 節點叢集
- [ ] 設定 master/data/ingest 節點角色分離
- [ ] 部署多個 OTEL Collector 實例 (load balanced)
- [ ] 使用 dedicated master nodes

### 效能調優
- [ ] 根據記憶體調整 ES_JAVA_OPTS (建議 50% 系統記憶體)
- [ ] 調整 Logstash pipeline workers 數量
- [ ] 設定適當的 OTEL Collector batch size
- [ ] 監控 index 大小，調整 shard 數量

### 監控
- [ ] 設定 Elasticsearch cluster health 告警
- [ ] 監控 OTEL Collector 的 dropped spans/metrics
- [ ] 設定磁碟空間告警
- [ ] 監控 JVM heap 使用率

## 常見問題

### 從 8.13.4 升級

Elasticsearch 9 無法直接開啟 8.13 的資料卷。不需要舊資料時，清除後重新啟動（**會刪除所有資料**）：
```bash
docker compose down -v
```
需要保留舊資料時，請先將 `ELASTIC_VERSION` 升到最新的 8.19.x 並用 Kibana 的 Upgrade Assistant 檢查，再升到 9.x。

### Elasticsearch 啟動失敗

```bash
# Linux: 調整 vm.max_map_count
sudo sysctl -w vm.max_map_count=262144
echo 'vm.max_map_count=262144' | sudo tee -a /etc/sysctl.conf
```

### 記憶體不足

調整 `.env` 中的記憶體設定：
```
ES_JAVA_OPTS=-Xms512m -Xmx512m
LS_JAVA_OPTS=-Xms256m -Xmx256m
```

### 重置所有資料

```bash
docker compose down -v
docker compose up -d
```

## 授權

MIT License
