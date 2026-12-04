# syntax=docker/dockerfile:1
# API MercaNova (.NET 10). Contexto de build: backend/
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY MercaNova.Api/MercaNova.Api.csproj MercaNova.Api/
RUN dotnet restore MercaNova.Api/MercaNova.Api.csproj
COPY MercaNova.Api/ MercaNova.Api/
RUN dotnet publish MercaNova.Api/MercaNova.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
# Usuario no root provisto por la imagen oficial.
USER $APP_UID
ENTRYPOINT ["dotnet", "MercaNova.Api.dll"]
