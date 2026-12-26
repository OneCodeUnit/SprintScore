# syntax=docker/dockerfile:1

# ---- сборка -----------------------------------------------------------------
ARG APP_SOURCE=build
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Сначала только файл проекта: слой с restore переживает правки кода.
COPY src/SprintScore/SprintScore.csproj src/SprintScore/
RUN dotnet restore src/SprintScore/SprintScore.csproj \
        -r linux-x64 \
        -p:Configuration=Release \
        -p:SelfContained=false \
        -p:ContinuousIntegrationBuild=true \
        -p:UseAppHost=false

COPY . .
RUN dotnet publish src/SprintScore/SprintScore.csproj \
        --configuration Release \
        -r linux-x64 \
        --self-contained false \
        -p:ContinuousIntegrationBuild=true \
        -p:UseAppHost=false \
        --no-restore \
        --output /app/publish

# ---- рантайм ----------------------------------------------------------------
FROM scratch AS ci
COPY .ci-publish/ /app/publish/

FROM ${APP_SOURCE} AS selected

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app

# curl нужен только для HEALTHCHECK — в базовом образе его нет.
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl \
 && rm -rf /var/lib/apt/lists/*

COPY --from=selected /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
ENV ASPNETCORE_ENVIRONMENT=Production
# Приложение стоит за обратным прокси: доверяем X-Forwarded-For и X-Forwarded-Proto.
ENV ASPNETCORE_FORWARDEDHEADERS_ENABLED=true

EXPOSE 8080

# APP_UID задан в базовом образе: работаем не от root.
USER $APP_UID

HEALTHCHECK --interval=30s --timeout=3s --start-period=15s --retries=3 \
    CMD curl --fail --silent --show-error http://localhost:8080/healthz || exit 1

ENTRYPOINT ["dotnet", "SprintScore.dll"]
