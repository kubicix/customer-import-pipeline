# Build context is the repository root: docker build -f src/CustomerImport.Api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first, so the restore layer is cached until a package or reference changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/CustomerImport.Domain/CustomerImport.Domain.csproj src/CustomerImport.Domain/
COPY src/CustomerImport.Application/CustomerImport.Application.csproj src/CustomerImport.Application/
COPY src/CustomerImport.Infrastructure/CustomerImport.Infrastructure.csproj src/CustomerImport.Infrastructure/
COPY src/CustomerImport.Api/CustomerImport.Api.csproj src/CustomerImport.Api/
RUN dotnet restore src/CustomerImport.Api/CustomerImport.Api.csproj

COPY src/ src/
RUN dotnet publish src/CustomerImport.Api/CustomerImport.Api.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN mkdir -p /data/uploads && chown $APP_UID /data/uploads
EXPOSE 8080
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "CustomerImport.Api.dll"]
