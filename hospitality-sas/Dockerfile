# ---- Stage 1: Build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0-preview AS build
WORKDIR /src

# Copy solution-level project files first for layer caching
COPY src/HospitalitySaaS.Domain/HospitalitySaaS.Domain.csproj src/HospitalitySaaS.Domain/
COPY src/HospitalitySaaS.Infrastructure/HospitalitySaaS.Infrastructure.csproj src/HospitalitySaaS.Infrastructure/
COPY src/HospitalitySaaS.Application/HospitalitySaaS.Application.csproj src/HospitalitySaaS.Application/
COPY src/HospitalitySaaS.Api/HospitalitySaaS.Api.csproj src/HospitalitySaaS.Api/
RUN dotnet restore src/HospitalitySaaS.Api/HospitalitySaaS.Api.csproj

# Copy everything else and build
COPY src/ src/
WORKDIR /src/src/HospitalitySaaS.Api
RUN dotnet publish -c Release -o /app/publish --no-restore

# ---- Stage 2: Runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0-preview AS runtime
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "HospitalitySaaS.Api.dll"]
