# Build
FROM mcr.microsoft.com/dotnet/sdk:6.0 AS build
WORKDIR /src
COPY . ./
RUN dotnet restore
RUN dotnet publish -c Release -o /app/publish

# Run
FROM mcr.microsoft.com/dotnet/runtime:6.0
WORKDIR /app
# Create /log so volume mount works even if user forgets
RUN mkdir -p /log
COPY --from=build /app/publish ./
ENTRYPOINT ["dotnet", "OlympusThreadedLogger.dll"]

ENV DOTNET_EnableDiagnostics=0