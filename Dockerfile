FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY api/ api/
RUN dotnet restore api/PhotoBatch.csproj --configfile api/NuGet.Config
COPY web/index.html api/wwwroot/index.html
RUN dotnet publish api/PhotoBatch.csproj --no-restore -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ ./
ENV PhotoBatchData=/data
EXPOSE 8080
ENTRYPOINT ["dotnet", "PhotoBatch.dll"]
