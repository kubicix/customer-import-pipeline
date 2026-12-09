# Build context is the repository root: docker build -f src/CustomerImport.Migrator/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first, so the restore layer is cached until a package or reference changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/CustomerImport.Domain/CustomerImport.Domain.csproj src/CustomerImport.Domain/
COPY src/CustomerImport.Application/CustomerImport.Application.csproj src/CustomerImport.Application/
COPY src/CustomerImport.Infrastructure/CustomerImport.Infrastructure.csproj src/CustomerImport.Infrastructure/
COPY src/CustomerImport.Migrator/CustomerImport.Migrator.csproj src/CustomerImport.Migrator/
RUN dotnet restore src/CustomerImport.Migrator/CustomerImport.Migrator.csproj

COPY src/ src/
RUN dotnet publish src/CustomerImport.Migrator/CustomerImport.Migrator.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "CustomerImport.Migrator.dll"]
