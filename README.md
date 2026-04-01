# Enterprise ELK + OpenTelemetry Stack

企業級 ELK (Elasticsearch, Logstash, Kibana) 可觀測性平台，原生支援 OpenTelemetry 協定。

## 架構概覽

```
┌─────────────────────────────────────────────────────────────────────┐
│                        Application Layer                           │
│  ┌──────────┐  ┌──────────┐  ┌──────────┐  ┌──────────────────┐   │
│  │  App A   │  │  App B   │  │  App C   │  │  Infrastructure  │   │
│  │(OTLP SDK)│  │(OTLP SDK)│  │(OTLP SDK)│  │    (Filebeat)    │   │
│  └────┬─────┘  └────┬─────┘  └────┬─────┘  └────────┬─────────┘   │
│       │              │              │                 │             │
└───────┼──────────────┼──────────────┼─────────────────┼─────────────┘
        │              │              │                 │
        ▼              ▼              ▼                 │
┌───────────────────────────────────────────┐           │
│       OpenTelemetry Collector             │           │
│  ┌──────────┐ ┌────────────┐ ┌────────┐  │           │
│  │ Receivers│→│ Processors │→│Exporters│  │           │
│  │  (OTLP)  │ │  (batch,   │ │  (ES,  │  │           │
│  │          │ │  filter,   │ │ debug) │  │           │
│  │          │ │  resource) │ │        │  │           │
│  └──────────┘ └────────────┘ └───┬────┘  │           │
│    :4317 gRPC / :4318 HTTP       │       │           │
└──────────────────────────────────┼───────┘           │
                                   │                   │
                    ┌──────────────┼───────────────┐   │
                    │              │               │   │
                    ▼              ▼               │   │
┌──────────────────────────────────────────────────┼───┼──────────┐
│                  Data Layer                      │   │          │
│  ┌──────────────────────┐  ┌─────────────────┐   │   │          │
│  │    Elasticsearch     │  │    Logstash      │◄──┘   │          │
│  │  ┌───────────────┐   │  │  ┌───────────┐  │◄──────┘          │
│  │  │ otel-traces-* │   │  │  │  Pipeline │  │                  │
│  │  │ otel-metrics-*│   │  │  │ Processing│  │                  │
│  │  │ otel-logs-*   │   │  │  └─────┬─────┘  │                  │
│  │  │ logs-beats-*  │   │  │        │        │                  │
│  │  │ logs-syslog-* │   │  └────────┼────────┘                  │
│  │  └───────────────┘   │           │                           │
│  │        :9200         │◄──────────┘                           │
│  └──────────┬───────────┘                                       │
│             │                                                    │
└─────────────┼────────────────────────────────────────────────────┘
              │
              ▼
┌──────────────────────┐
│       Kibana         │
│  ┌────────────────┐  │
│  │   Dashboards   │  │
│  │   Discover     │  │
│  │   APM          │  │
│  │   Observability│  │
│  └────────────────┘  │
│       :5601          │
└──────────────────────┘
```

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
# 編輯 .env.local 修改密碼和設定
```

**重要安全事項**: 請務必修改 `.env` 中的預設密碼：
- `ELASTIC_PASSWORD` - Elasticsearch 管理員密碼
- `KIBANA_SYSTEM_PASSWORD` - Kibana 系統帳號密碼

### 3. 啟動服務

**Linux/macOS:**
```bash
chmod +x scripts/*.sh
./scripts/start.sh
```

**Windows (PowerShell):**
```powershell
.\scripts\start.ps1
```

**或直接使用 Docker Compose:**
```bash
docker compose up -d
```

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

## 服務端點

| 服務 | 端點 | 說明 |
|------|------|------|
| Elasticsearch | http://localhost:9200 | 搜尋引擎 API |
| Kibana | http://localhost:5601 | 視覺化儀表板 |
| OTEL Collector (gRPC) | localhost:4317 | OTLP gRPC 接收端 |
| OTEL Collector (HTTP) | http://localhost:4318 | OTLP HTTP 接收端 |
| Logstash (Beats) | localhost:5044 | Beats 輸入端 |
| Logstash (TCP/UDP) | localhost:5000 | Syslog 輸入端 |
| OTEL Health | http://localhost:13133 | 健康檢查 |
| OTEL zPages | http://localhost:55679 | 除錯 UI |

## 目錄結構

```
elk-otel-stack/
├── docker-compose.yml            # 主要 Docker Compose 設定
├── docker-compose.sample.yml     # 範例應用程式 (overlay)
├── .env                          # 環境變數
├── .gitignore
├── elasticsearch/
│   └── config/
│       └── elasticsearch.yml     # ES 設定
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
├── scripts/
│   ├── start.sh / start.ps1     # 啟動腳本
│   ├── stop.sh                  # 停止腳本
│   ├── health-check.sh / .ps1   # 健康檢查
│   └── test-telemetry.sh        # 測試遙測資料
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

### .NET (OTLP gRPC)

```csharp
// Install: OpenTelemetry.Exporter.OpenTelemetryProtocol
builder.Services.AddOpenTelemetry()
    .WithTracing(b => b
        .SetResourceBuilder(ResourceBuilder.CreateDefault()
            .AddService("my-dotnet-service"))
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddOtlpExporter(o => {
            o.Endpoint = new Uri("http://localhost:4317");
        }))
    .WithMetrics(b => b
        .AddAspNetCoreInstrumentation()
        .AddOtlpExporter(o => {
            o.Endpoint = new Uri("http://localhost:4317");
        }));
```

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
docker compose -f docker-compose.yml -f docker-compose.sample.yml up -d
```

## 資料保留策略 (ILM)

透過 Index Lifecycle Management 自動管理資料生命週期：

| 階段 | 保留時間 | 動作 |
|------|----------|------|
| Hot | 7 天 | 自動 rollover (50GB 或 7 天) |
| Warm | 30 天 | shrink + force merge |
| Delete | 90 天 | 自動刪除 |

可在 `.env` 中調整：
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
