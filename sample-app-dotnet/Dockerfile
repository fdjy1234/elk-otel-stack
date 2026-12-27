# =============================================================================
# Multi-stage Dockerfile for the .NET samples
# =============================================================================
# The build argument PROJECT names the sample to publish, for example SampleApi.
# =============================================================================

# Stage 1: Build
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG PROJECT
WORKDIR /src

# The samples reference projects next to them, so the whole folder is needed
COPY . .
RUN dotnet publish "$PROJECT/$PROJECT.csproj" -c Release -o /app/publish

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
ARG PROJECT
WORKDIR /app

# HTTP client for the healthcheck (the runtime image has none)
COPY --from=busybox:1.37-musl /bin/busybox /bin/wget

COPY --from=build /app/publish .

# Logs wait here while the platform is unreachable; only the application may write to it
RUN install -d -m 0700 -o $APP_UID /app/App_Data

# Set environment variables (the port is set in appsettings.json)
ENV DOTNET_EnableDiagnostics=0
ENV APP_DLL=${PROJECT}.dll

EXPOSE 8080

# Non-root user built into the base image
USER $APP_UID
# Through the shell to expand APP_DLL; "$@" passes the container's arguments on to the application
ENTRYPOINT ["sh", "-c", "exec dotnet $APP_DLL \"$@\"", "--"]
