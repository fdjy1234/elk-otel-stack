# =============================================================================
# Multi-stage Dockerfile for .NET Sample API
# =============================================================================

# Stage 1: Build
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Copy project file and restore dependencies
COPY SampleApi.csproj .
RUN dotnet restore

# Copy source code and publish
COPY . .
RUN dotnet publish -c Release -o /app/publish --no-restore

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app

# HTTP client for the healthcheck (the runtime image has none)
COPY --from=busybox:1.37-musl /bin/busybox /bin/wget

COPY --from=build /app/publish .

# Set environment variables (the port is set in appsettings.json)
ENV DOTNET_EnableDiagnostics=0

EXPOSE 8080

# Non-root user built into the base image
USER $APP_UID
ENTRYPOINT ["dotnet", "SampleApi.dll"]
