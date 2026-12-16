FROM node:22-bookworm-slim AS web
WORKDIR /src/web
COPY web/package*.json ./
COPY web/vendor/ ./vendor/
RUN if [ -f package-lock.json ]; then npm ci --no-audit --no-fund; \
    else npm install --no-audit --no-fund; fi
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY api/ api/
RUN dotnet restore api/PhotoBatch.csproj --configfile api/NuGet.Config
COPY --from=web /src/web/dist/ api/wwwroot/
RUN dotnet publish api/PhotoBatch.csproj --no-restore -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ ./
ENV PhotoBatchData=/data
EXPOSE 8080
ENTRYPOINT ["dotnet", "PhotoBatch.dll"]
