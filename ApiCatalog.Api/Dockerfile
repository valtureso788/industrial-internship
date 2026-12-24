FROM node:24-alpine AS frontend
WORKDIR /src/ClientApp
COPY ApiCatalog.Api/ClientApp/package*.json ./
RUN npm ci
COPY ApiCatalog.Api/ClientApp/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
COPY --from=frontend /src/wwwroot ./ApiCatalog.Api/wwwroot
RUN dotnet restore ApiCatalog.Api/ApiCatalog.Api.csproj
RUN dotnet publish ApiCatalog.Api/ApiCatalog.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "ApiCatalog.Api.dll"]
