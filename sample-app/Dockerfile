FROM python:3.15-slim

WORKDIR /app

COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt

COPY app.py .

ENV OTEL_EXPORTER_OTLP_ENDPOINT=otel-collector:4317
ENV OTEL_SERVICE_NAME=sample-python-app
ENV DEPLOYMENT_ENV=docker

CMD ["python", "-u", "app.py"]
