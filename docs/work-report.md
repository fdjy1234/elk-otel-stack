# 工作報告：企業 ELK + OpenTelemetry 可觀測性平台

**日期**: 2026-04-01  
**專案**: elk-otel-stack  
**位置**: `C:\Users\fdjy1\projects\elk-otel-stack`

> **2026-12-26 更新**：本報告為初版紀錄。版本、索引名稱與 metrics 儲存方式已變更，現況請見 [README](../README.md)。

---

## 一、專案目標

在企業內部建構一套完整的 ELK (Elasticsearch, Logstash, Kibana) 可觀測性系統，原生支援 OpenTelemetry 協定，實現 Traces、Metrics、Logs 三大遙測訊號的統一收集、儲存與視覺化。

---

## 二、技能搜尋結果

| 來源 | 搜尋結果 |
|------|----------|
| awesome-agent-skills | 未找到 ELK/OTEL 專用 skill。找到 `appinsights-instrumentation` (Azure 專用，不適用) |
| awesome-openclaw-skills | DevOps & Cloud 分類有 393 個 skill，但無 ELK+OTEL 專用 |
| awesome-copilot skills | 找到 `docker`、`devops`、`multi-stage-dockerfile` 等相關 skill，已參考 |
| 本地已安裝 skills | 已載入 `devops`、`docker` skills 作為設計參考 |

**結論**: 目前生態系中無現成的 ELK+OpenTelemetry 整合 skill，因此從零建構整個專案。

---

## 三、交付成果

### 3.1 核心架構元件 (共 6 個服務)

| 元件 | 版本 | 用途 | 端口 |
|------|------|------|------|
| Elasticsearch | 8.13.4 | 資料儲存與搜尋引擎 | 9200, 9300 |
| Logstash | 8.13.4 | 傳統日誌處理管道 | 5044, 5000, 9600 |
| Kibana | 8.13.4 | 視覺化儀表板 | 5601 |
| OTEL Collector | 0.96.0 | OpenTelemetry 遙測中樞 | 4317, 4318, 13133, 55679 |
| Filebeat | 8.13.4 | Docker 容器日誌收集 | - |
| Setup | 8.13.4 | 一次性初始化 (密碼、索引、ILM) | - |

### 3.2 檔案清單 (共 18 個檔案)

| 檔案 | 說明 |
|------|------|
| `docker-compose.yml` | 主要 Docker Compose 設定，定義所有服務 |
| `docker-compose.sample.yml` | 範例應用程式 overlay |
| `.env` | 環境變數 (版本、密碼、端口、記憶體) |
| `.gitignore` | Git 排除規則 |
| `elasticsearch/config/elasticsearch.yml` | ES 叢集設定 |
| `logstash/config/logstash.yml` | Logstash 核心設定 |
| `logstash/config/pipelines.yml` | Pipeline 設定 |
| `logstash/pipeline/01-beats-input.conf` | Beats 輸入處理 (JSON parse, GeoIP, User Agent) |
| `logstash/pipeline/02-syslog-input.conf` | Syslog 輸入處理 (grok parse) |
| `logstash/pipeline/03-json-input.conf` | JSON/HTTP 輸入 (trace context 提取) |
| `kibana/config/kibana.yml` | Kibana 設定 (含 APM UI 啟用) |
| `otel-collector/otel-collector-config.yaml` | OTEL Collector 完整設定 |
| `filebeat/config/filebeat.yml` | Docker 日誌自動發現 |
| `scripts/start.sh` / `start.ps1` | 啟動腳本 (Linux + Windows) |
| `scripts/stop.sh` | 停止腳本 |
| `scripts/health-check.sh` / `health-check.ps1` | 健康檢查 (Linux + Windows) |
| `scripts/test-telemetry.sh` | 測試遙測資料發送 |
| `sample-app/app.py` | Python 範例應用 (完整 OTEL 整合) |
| `sample-app/requirements.txt` | Python 依賴 |
| `sample-app/Dockerfile` | 範例應用容器化 |
| `README.md` | 專案文件 (含架構圖、整合範例) |
| `docs/architecture.md` | 詳細架構設計文件 |

### 3.3 OpenTelemetry 支援範圍

| 遙測訊號 | 接收協定 | 儲存索引 | 狀態 |
|----------|----------|----------|------|
| Traces | OTLP gRPC/HTTP | `otel-traces-*` | ✅ |
| Metrics | OTLP gRPC/HTTP | `otel-metrics-*` | ✅ |
| Logs | OTLP gRPC/HTTP | `otel-logs-*` | ✅ |
| Host Metrics | hostmetrics receiver | `otel-metrics-*` | ✅ |
| Prometheus | prometheus receiver | `otel-metrics-*` | ✅ |

### 3.4 OTEL Collector 處理管道

```
Traces:   otlp → memory_limiter → resourcedetection → resource → filter → batch → elasticsearch
Metrics:  otlp + hostmetrics + prometheus → memory_limiter → resourcedetection → resource → batch → elasticsearch
Logs:     otlp → memory_limiter → resourcedetection → resource → batch → elasticsearch
```

---

## 四、安全性設計

| 項目 | 實作 |
|------|------|
| 認證機制 | Elasticsearch X-Pack Security (built-in) |
| 密碼管理 | 環境變數 (.env)，生產環境建議改用 Docker Secrets |
| 初始化安全 | Setup 容器自動設定 kibana_system 密碼 |
| 記憶體保護 | OTEL Collector memory_limiter (512MB limit) |
| 健康檢查過濾 | Filter processor 過濾 /health, /ready, /live spans |
| 網路隔離 | Docker bridge network (172.28.0.0/16) |

---

## 五、資料生命週期管理

透過 ILM (Index Lifecycle Management) 策略自動管理：

| 階段 | 觸發條件 | 動作 |
|------|----------|------|
| Hot | 7 天或 50GB | 寫入、rollover |
| Warm | 30 天 | shrink to 1 shard, force merge |
| Delete | 90 天 | 自動刪除 |

---

## 六、整合範例

README 中包含 4 種語言的應用程式整合範例：
- **Python**: OTLP gRPC 完整範例 (含 sample-app)
- **.NET**: ASP.NET Core + OpenTelemetry
- **Java**: Auto-instrumentation agent
- **Node.js**: OTLP HTTP

---

## 七、驗證結果

| 項目 | 結果 |
|------|------|
| Docker Compose 語法驗證 | ✅ 通過 (`docker compose config --quiet`) |
| 專案結構完整性 | ✅ 18 個檔案全部建立 |
| 跨平台腳本 | ✅ Bash (Linux/macOS) + PowerShell (Windows) |

---

## 八、使用方法

### 快速啟動
```powershell
cd C:\Users\fdjy1\projects\elk-otel-stack
.\scripts\start.ps1
```

### 含範例應用
```powershell
docker compose -f docker-compose.yml -f docker-compose.sample.yml up -d
```

### 健康檢查
```powershell
.\scripts\health-check.ps1
```

---

## 九、後續建議

1. **TLS 加密**: 生產環境務必啟用所有元件間的 TLS 通訊
2. **Cluster 部署**: Elasticsearch 至少 3 節點以確保高可用性
3. **告警設定**: 整合 ElastAlert 或 Kibana Alerting 設定告警規則
4. **Kibana Dashboard**: 建立自訂 Dashboard 模板，覆蓋 APM、基礎設施、業務指標
5. **備份策略**: 設定 Elasticsearch Snapshot 定期備份至 S3/NFS
6. **容量規劃**: 根據實際日誌量調整 shard 數量與節點規格
