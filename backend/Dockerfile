# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props ./
COPY src/ChurnIntelligence.Domain/ChurnIntelligence.Domain.csproj src/ChurnIntelligence.Domain/
COPY src/ChurnIntelligence.Application/ChurnIntelligence.Application.csproj src/ChurnIntelligence.Application/
COPY src/ChurnIntelligence.Infrastructure/ChurnIntelligence.Infrastructure.csproj src/ChurnIntelligence.Infrastructure/
COPY src/ChurnIntelligence.Api/ChurnIntelligence.Api.csproj src/ChurnIntelligence.Api/

RUN dotnet restore src/ChurnIntelligence.Api/ChurnIntelligence.Api.csproj

COPY src/ src/

RUN dotnet publish src/ChurnIntelligence.Api/ChurnIntelligence.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Install curl explicitly so the container healthcheck works reliably on slim runtime images.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish ./

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0

EXPOSE 8080

USER $APP_UID

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD ["curl", "-fsS", "http://127.0.0.1:8080/health/live"]

ENTRYPOINT ["dotnet", "ChurnIntelligence.Api.dll"]
