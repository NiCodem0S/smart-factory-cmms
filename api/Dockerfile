# Stage 1: Build & publish .NET 8 API (+ ONNX model & Linux native runtime)
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY api/Api.csproj api/
RUN dotnet restore api/Api.csproj

COPY api/ api/
RUN dotnet publish api/Api.csproj -c Release -o /app/publish --no-restore

# Stage 2: Minimal ASP.NET Core 8 runtime
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# libgomp1 is required by Microsoft.ML.OnnxRuntime native libonnxruntime.so on Linux;
# curl is used by the Docker healthcheck probe.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgomp1 curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish ./

# Ensure Serilog rolling log directory is writable by the non-root app user
RUN mkdir -p /app/Logs && chown -R $APP_UID:$APP_UID /app/Logs

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DisableHttpsRedirection=true

EXPOSE 8080
USER $APP_UID

HEALTHCHECK --interval=15s --timeout=5s --start-period=45s --retries=5 \
    CMD curl -fsS http://127.0.0.1:8080/health/live || exit 1

ENTRYPOINT ["dotnet", "Api.dll"]
