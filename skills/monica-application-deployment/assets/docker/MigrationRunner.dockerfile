# Use the migration publish directory as context.
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0
FROM ${RUNTIME_IMAGE}
WORKDIR /app
COPY . .
USER $APP_UID
ENTRYPOINT ["dotnet", "MigrationRunner.dll"]
