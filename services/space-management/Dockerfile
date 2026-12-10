# syntax=docker/dockerfile:1
# Build context: raíz del monorepo  ->  docker build -f services/space-management/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /repo
COPY Directory.Build.props Directory.Packages.props ./
COPY libs/ libs/
COPY services/space-management/src/ services/space-management/src/
RUN dotnet restore services/space-management/src/SpaceManagementService.csproj
RUN dotnet publish services/space-management/src/SpaceManagementService.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
ARG VERSION=dev
LABEL org.opencontainers.image.source="https://github.com/andres161757/WorkSpaceManager" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.title="workspacemanager-space-management"
ENV ASPNETCORE_HTTP_PORTS=8080 APP_VERSION=${VERSION}
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=3s --retries=5 CMD curl -fsS http://localhost:8080/health || exit 1
ENTRYPOINT ["dotnet", "WorkSpaceManager.SpaceManagementService.dll"]
