# Build context is the repository root: docker build -f src/CustomerImport.Web/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project file first, so the restore layer is cached until a package changes. The Web project references no other
# project: it talks to the Api over HTTP only.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/CustomerImport.Web/CustomerImport.Web.csproj src/CustomerImport.Web/
RUN dotnet restore src/CustomerImport.Web/CustomerImport.Web.csproj

COPY src/CustomerImport.Web/ src/CustomerImport.Web/
RUN dotnet publish src/CustomerImport.Web/CustomerImport.Web.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "CustomerImport.Web.dll"]
