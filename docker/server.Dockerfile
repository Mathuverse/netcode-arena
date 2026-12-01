# syntax=docker/dockerfile:1
# Game server + browser client in one image. Build context: repo root.
FROM --platform=$BUILDPLATFORM node:22-bookworm-slim AS front
WORKDIR /repo/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
COPY shared/ /repo/shared/
RUN npm run build -- --outDir /out/wwwroot

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY shared/ shared/
COPY src/Arena.Sim/Arena.Sim.csproj src/Arena.Sim/
COPY src/Arena.Protocol/Arena.Protocol.csproj src/Arena.Protocol/
COPY src/Arena.Server/Arena.Server.csproj src/Arena.Server/
RUN dotnet restore src/Arena.Server/Arena.Server.csproj -a $TARGETARCH
COPY src/Arena.Sim/ src/Arena.Sim/
COPY src/Arena.Protocol/ src/Arena.Protocol/
COPY src/Arena.Server/ src/Arena.Server/
RUN dotnet publish src/Arena.Server/Arena.Server.csproj -c Release -a $TARGETARCH --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app .
COPY --from=front /out/wwwroot ./wwwroot
USER $APP_UID
# GC heap capped at 70 % of the container memory limit.
ENV URLS=http://0.0.0.0:8080 \
    DOTNET_gcServer=0 \
    DOTNET_GCHeapHardLimitPercent=0x46
EXPOSE 8080
HEALTHCHECK --interval=2s --timeout=3s --start-period=5s --retries=45 \
  CMD ["dotnet", "Arena.Server.dll", "healthcheck"]
ENTRYPOINT ["dotnet", "Arena.Server.dll"]
