# AiPos API — multi-stage build. docker build -t aipos-api .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props AiPos.slnx ./
COPY src/AiPos.Domain/AiPos.Domain.csproj src/AiPos.Domain/
COPY src/AiPos.Application/AiPos.Application.csproj src/AiPos.Application/
COPY src/AiPos.Infrastructure/AiPos.Infrastructure.csproj src/AiPos.Infrastructure/
COPY src/AiPos.Api/AiPos.Api.csproj src/AiPos.Api/
RUN dotnet restore src/AiPos.Api/AiPos.Api.csproj
COPY src/ src/
RUN dotnet publish src/AiPos.Api/AiPos.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# Non-root user; data-protection keys and uploads live on mounted volumes.
RUN mkdir -p /data/keys /app/wwwroot/uploads && chown -R app:app /data /app/wwwroot
COPY --from=build --chown=app:app /app .
USER app
ENV ASPNETCORE_URLS=http://+:8080 \
    DataProtection__KeysPath=/data/keys \
    DOTNET_gcServer=1
EXPOSE 8080
# Health: /health/live (process) and /health/ready (database) for your load balancer or orchestrator.
ENTRYPOINT ["dotnet", "AiPos.Api.dll"]
