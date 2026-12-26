# =============================================================================
# Sample Python Application with OpenTelemetry
# =============================================================================
# Demonstrates how to instrument a Python application to send
# traces, metrics, and logs to the ELK+OTEL stack
# =============================================================================

from opentelemetry import trace, metrics
from opentelemetry.sdk.trace import TracerProvider
from opentelemetry.sdk.trace.export import BatchSpanProcessor
from opentelemetry.sdk.metrics import MeterProvider
from opentelemetry.sdk.metrics.export import PeriodicExportingMetricReader
from opentelemetry.sdk.resources import Resource, SERVICE_NAME, SERVICE_VERSION
from opentelemetry.exporter.otlp.proto.grpc.trace_exporter import OTLPSpanExporter
from opentelemetry.exporter.otlp.proto.grpc.metric_exporter import OTLPMetricExporter
from opentelemetry.sdk._logs import LoggerProvider
from opentelemetry.sdk._logs.export import BatchLogRecordProcessor
from opentelemetry.exporter.otlp.proto.grpc._log_exporter import OTLPLogExporter
from opentelemetry.instrumentation.logging.handler import LoggingHandler

import logging
import time
import random
import os

# Configuration
OTEL_ENDPOINT = os.getenv("OTEL_EXPORTER_OTLP_ENDPOINT", "localhost:4317")
SERVICE_RESOURCE = Resource.create({
    SERVICE_NAME: os.getenv("OTEL_SERVICE_NAME", "sample-python-app"),
    SERVICE_VERSION: "1.0.0",
    "deployment.environment": os.getenv("DEPLOYMENT_ENV", "development"),
    "service.namespace": "enterprise",
})


def setup_tracing():
    """Configure OpenTelemetry tracing."""
    exporter = OTLPSpanExporter(endpoint=OTEL_ENDPOINT, insecure=True)
    provider = TracerProvider(resource=SERVICE_RESOURCE)
    provider.add_span_processor(BatchSpanProcessor(exporter))
    trace.set_tracer_provider(provider)
    return trace.get_tracer(__name__)


def setup_metrics():
    """Configure OpenTelemetry metrics."""
    exporter = OTLPMetricExporter(endpoint=OTEL_ENDPOINT, insecure=True)
    reader = PeriodicExportingMetricReader(exporter, export_interval_millis=5000)
    provider = MeterProvider(resource=SERVICE_RESOURCE, metric_readers=[reader])
    metrics.set_meter_provider(provider)
    return metrics.get_meter(__name__)


def setup_logging():
    """Configure OpenTelemetry logging."""
    exporter = OTLPLogExporter(endpoint=OTEL_ENDPOINT, insecure=True)
    logger_provider = LoggerProvider(resource=SERVICE_RESOURCE)
    logger_provider.add_log_record_processor(BatchLogRecordProcessor(exporter))
    handler = LoggingHandler(logger_provider=logger_provider)

    logger = logging.getLogger("sample-app")
    logger.setLevel(logging.INFO)
    logger.addHandler(handler)
    # Also log to console
    logger.addHandler(logging.StreamHandler())
    return logger


def create_instruments(meter):
    """Create each metric instrument once; they are reused for every request."""
    request_counter = meter.create_counter(
        "http.server.request.count",
        description="Total HTTP requests",
        unit="1",
    )
    request_duration = meter.create_histogram(
        "http.server.request.duration",
        description="HTTP request duration",
        unit="ms",
    )
    return request_counter, request_duration


def simulate_request(tracer, request_counter, request_duration, logger):
    """Simulate an HTTP request with tracing, metrics, and logging."""
    endpoints = ["/api/users", "/api/orders", "/api/products", "/api/health"]
    methods = ["GET", "POST", "PUT", "DELETE"]
    status_codes = [200, 200, 200, 201, 400, 404, 500]

    endpoint = random.choice(endpoints)
    method = random.choice(methods)
    status_code = random.choice(status_codes)
    duration = random.uniform(10, 500)

    with tracer.start_as_current_span(
        f"{method} {endpoint}",
        attributes={
            "http.method": method,
            "http.url": f"http://localhost:8080{endpoint}",
            "http.status_code": status_code,
            "http.route": endpoint,
        },
    ) as span:
        # Simulate work
        time.sleep(duration / 1000)

        # Record metrics
        request_counter.add(1, {"http.method": method, "http.route": endpoint})
        request_duration.record(duration, {"http.method": method, "http.route": endpoint})

        # Log the request
        if status_code >= 500:
            span.set_status(trace.StatusCode.ERROR, "Internal Server Error")
            logger.error(f"{method} {endpoint} -> {status_code} ({duration:.1f}ms)")
        elif status_code >= 400:
            logger.warning(f"{method} {endpoint} -> {status_code} ({duration:.1f}ms)")
        else:
            logger.info(f"{method} {endpoint} -> {status_code} ({duration:.1f}ms)")

        # Simulate nested spans for database calls
        with tracer.start_as_current_span(
            "db.query",
            attributes={
                "db.system": "postgresql",
                "db.statement": f"SELECT * FROM {endpoint.split('/')[-1]}",
                "db.name": "enterprise_db",
            },
        ):
            db_duration = random.uniform(1, 50)
            time.sleep(db_duration / 1000)
            logger.info(f"  DB query completed ({db_duration:.1f}ms)")


def main():
    """Main entry point."""
    print("============================================")
    print(" Sample Python App with OpenTelemetry")
    print(f" OTEL Endpoint: {OTEL_ENDPOINT}")
    print("============================================")

    tracer = setup_tracing()
    meter = setup_metrics()
    logger = setup_logging()
    request_counter, request_duration = create_instruments(meter)

    logger.info("Application started - sending telemetry data")

    try:
        while True:
            simulate_request(tracer, request_counter, request_duration, logger)
            time.sleep(random.uniform(0.5, 2.0))
    except KeyboardInterrupt:
        logger.info("Application stopped by user")
        print("\nShutting down...")


if __name__ == "__main__":
    main()
