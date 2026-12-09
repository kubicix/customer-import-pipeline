# Build context is the repository root: docker build -f src/CustomerImport.Worker/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first, so the restore layer is cached until a package or reference changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/CustomerImport.Domain/CustomerImport.Domain.csproj src/CustomerImport.Domain/
COPY src/CustomerImport.Application/CustomerImport.Application.csproj src/CustomerImport.Application/
COPY src/CustomerImport.Infrastructure/CustomerImport.Infrastructure.csproj src/CustomerImport.Infrastructure/
COPY src/CustomerImport.Worker/CustomerImport.Worker.csproj src/CustomerImport.Worker/
RUN dotnet restore src/CustomerImport.Worker/CustomerImport.Worker.csproj

COPY src/ src/
RUN dotnet publish src/CustomerImport.Worker/CustomerImport.Worker.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN mkdir -p /data/uploads && chown $APP_UID /data/uploads
ENV DOTNET_gcServer=0
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "CustomerImport.Worker.dll"]
