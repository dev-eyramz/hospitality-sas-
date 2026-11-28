# ---- Stage 1: Build frontend ----
FROM node:22-alpine AS frontend-build
WORKDIR /ui

COPY ui/package.json ui/package-lock.json ./
RUN npm ci

COPY ui/ .
RUN npm run build

# ---- Stage 1b: Build customer storefront ----
FROM node:22-alpine AS storefront-build
WORKDIR /storefront

COPY storefront/package.json storefront/package-lock.json ./
RUN npm ci

COPY storefront/ .
RUN npm run build

# ---- Stage 2: Build backend ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy solution-level project files first for layer caching
COPY src/HospitalitySaaS.Domain/HospitalitySaaS.Domain.csproj src/HospitalitySaaS.Domain/
COPY src/HospitalitySaaS.Infrastructure/HospitalitySaaS.Infrastructure.csproj src/HospitalitySaaS.Infrastructure/
COPY src/HospitalitySaaS.Application/HospitalitySaaS.Application.csproj src/HospitalitySaaS.Application/
COPY src/HospitalitySaaS.Api/HospitalitySaaS.Api.csproj src/HospitalitySaaS.Api/
RUN dotnet restore src/HospitalitySaaS.Api/HospitalitySaaS.Api.csproj

# Copy everything else and build
COPY src/ src/
COPY --from=frontend-build /ui/dist/ src/HospitalitySaaS.Api/wwwroot/
COPY --from=storefront-build /storefront/dist/ src/HospitalitySaaS.Api/wwwroot/shop/
WORKDIR /src/src/HospitalitySaaS.Api
RUN dotnet publish -c Release -o /app/publish --no-restore

# ---- Stage 3: Runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["sh", "-c", "exec dotnet HospitalitySaaS.Api.dll --urls http://+:${PORT:-8080}"]
