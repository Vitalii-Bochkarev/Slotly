FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Slotly.Api/Slotly.Api.csproj Slotly.Api/
COPY Slotly.Contracts/Slotly.Contracts.csproj Slotly.Contracts/
COPY Slotly.Domain/Slotly.Domain.csproj Slotly.Domain/
COPY Slotly.Infrastructure/Slotly.Infrastructure.csproj Slotly.Infrastructure/
COPY Slotly.Worker/Slotly.Worker.csproj Slotly.Worker/
COPY docker/Slotly.Migrator/Slotly.Migrator.csproj docker/Slotly.Migrator/
RUN dotnet restore Slotly.Api/Slotly.Api.csproj \
    && dotnet restore Slotly.Worker/Slotly.Worker.csproj \
    && dotnet restore docker/Slotly.Migrator/Slotly.Migrator.csproj
COPY Slotly.Api/ Slotly.Api/
COPY Slotly.Contracts/ Slotly.Contracts/
COPY Slotly.Domain/ Slotly.Domain/
COPY Slotly.Infrastructure/ Slotly.Infrastructure/
COPY Slotly.Worker/ Slotly.Worker/
COPY docker/Slotly.Migrator/ docker/Slotly.Migrator/

FROM build AS publish-api
RUN dotnet publish Slotly.Api/Slotly.Api.csproj -c Release --no-restore -o /out /p:UseAppHost=false

FROM build AS publish-worker
RUN dotnet publish Slotly.Worker/Slotly.Worker.csproj -c Release --no-restore -o /out /p:UseAppHost=false

FROM build AS publish-migrate
RUN dotnet publish docker/Slotly.Migrator/Slotly.Migrator.csproj -c Release --no-restore -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
USER $APP_UID

FROM runtime AS api
COPY --from=publish-api /out/ ./
EXPOSE 8080
ENTRYPOINT ["dotnet", "Slotly.Api.dll"]

FROM runtime AS worker
COPY --from=publish-worker /out/ ./
ENTRYPOINT ["dotnet", "Slotly.Worker.dll"]

FROM runtime AS migrate
COPY --from=publish-migrate /out/ ./
ENTRYPOINT ["dotnet", "Slotly.Migrator.dll"]
