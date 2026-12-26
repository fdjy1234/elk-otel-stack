# 系統架構文件

## 1. 架構設計原則

### 1.1 可觀測性三大支柱
- **Traces (追蹤)**: 追蹤請求在分散式系統中的完整路徑
- **Metrics (指標)**: 系統效能的數值量測 (CPU、記憶體、請求數等)
- **Logs (日誌)**: 事件的文字記錄

### 1.2 設計決策

| 決策 | 選擇 | 理由 |
|------|------|------|
| 遙測協定 | OpenTelemetry (OTLP) | 廠商中立的開放標準，CNCF 畢業專案 |
| 搜尋引擎 | Elasticsearch 9.x | 成熟穩定、全文搜尋能力強 |
| 資料處理 | Logstash + OTEL Collector | Logstash 處理傳統日誌、OTEL 處理遙測資料 |
| 視覺化 | Kibana | 與 Elasticsearch 原生整合 |
| 日誌收集 | Filebeat | 輕量級、Docker 整合佳 |
| 部署方式 | Docker Compose | 企業內網部署、易於管理 |

## 2. 元件說明

### 2.1 OpenTelemetry Collector

OTEL Collector 是遙測資料的中央處理樞紐：

```
Receivers → Processors → Exporters
```

**Receivers (接收器)**:
- `otlp`: 接收 gRPC (:4317) 和 HTTP (:4318) 格式的 OTLP 資料
- `host_metrics`: 收集主機層級指標
- `prometheus`: 抓取 Prometheus 格式指標

**Processors (處理器)**:
- `memory_limiter`: 防止記憶體溢出 (OOM)
- `resource_detection`: 自動偵測環境資訊
- `resource`: 應用程式未設定時補上預設屬性
- `filter`: 過濾不需要的資料 (例如 health check)

**Exporters (匯出器)**:
- `elasticsearch`: 直接寫入 ES (metrics, logs)
- `otlp_grpc/apm`: 將 traces 送至 APM Server，供 Kibana APM 使用
- `debug`: 除錯輸出

### 2.2 Elasticsearch

作為資料儲存與搜尋引擎：

**索引結構**:
- `traces-apm-default`: OpenTelemetry 追蹤資料
- `metrics-*.otel-default`: OpenTelemetry 指標資料
- `logs-*.otel-default`: OpenTelemetry 日誌資料
- `logs-beats-default`: Filebeat 收集的日誌
- `logs-syslog-default`: Syslog 日誌
- `logs-application-default`: 應用程式日誌

**ILM 生命週期管理**:
- Hot → Warm → Delete 三階段管理
- 自動 rollover 防止單一索引過大
- 透過 `logs@custom`、`metrics@custom`、`traces@custom` 套用到所有 data stream

### 2.3 Logstash

處理傳統日誌來源：

**Pipeline 架構**:
1. `beats-pipeline`: 接收 Filebeat 資料，解析 JSON、enrichment
2. `syslog-pipeline`: 接收 syslog 格式，grok 解析
3. `json-pipeline`: 接收 HTTP JSON 格式，提取 trace context

### 2.4 Kibana

視覺化與分析介面：
- **Discover**: 即時日誌搜尋與過濾
- **Dashboard**: 自訂儀表板
- **APM**: 應用效能監控 (trace 分析)
- **Observability**: 統一可觀測性介面

### 2.5 Filebeat

輕量級日誌收集器：
- 自動發現 Docker 容器日誌
- Docker metadata enrichment
- 輸出至 Logstash 進行進一步處理

## 3. 資料流程

### 3.1 應用程式遙測 (OTLP)
```
App (OTLP SDK) 
  → OTEL Collector (:4317/:4318)
    → Processors (filter, enrich)
      ├─ metrics, logs → Elasticsearch (metrics-*.otel-default, logs-*.otel-default)
      └─ traces → APM Server → Elasticsearch (traces-apm-default)
```

### 3.2 Docker 容器日誌
```
Docker containers
  → Filebeat (autodiscover)
    → Logstash (:5044 beats input)
      → Filter (JSON parse, enrichment)
        → Elasticsearch (logs-beats-default)
```

### 3.3 Syslog 日誌
```
Network devices / Servers
  → Logstash (:5000 TCP/UDP)
    → Filter (grok parse, timestamp)
      → Elasticsearch (logs-syslog-default)
```

## 4. 網路架構

```
elk-otel-net (172.28.0.0/16)
├── elasticsearch:9200, 9300
├── logstash:5044, 5000, 8080 (主機 8081), 9600
├── apm-server:8200 (internal)
├── kibana:5601
├── otel-collector:4317, 4318, 13133, 55679, 8888
└── filebeat (internal)
```

## 5. 安全架構

### 5.1 認證
- Elasticsearch: 內建安全功能 (X-Pack Security)
- Kibana: 透過 Elasticsearch 認證
- OTEL Collector: 可配置 Bearer Token / mTLS

### 5.2 授權
- RBAC (Role-Based Access Control)
- 建議角色分離: admin, read-only, ingester

### 5.3 加密
- 生產環境建議啟用 TLS 加密通訊
- 支援 mTLS 雙向認證

## 6. 擴展方案

### 6.1 水平擴展
- Elasticsearch: 增加 data nodes
- OTEL Collector: 搭配 Load Balancer 部署多實例
- Logstash: 增加 pipeline workers 或部署多實例

### 6.2 多叢集架構
- Cross-Cluster Replication (CCR) 跨叢集複製
- Cross-Cluster Search (CCS) 跨叢集搜尋
