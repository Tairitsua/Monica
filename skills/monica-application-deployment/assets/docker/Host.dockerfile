# Build with the Linux publish directory as context. Choose the product entrypoint.
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0
FROM ${RUNTIME_IMAGE}
WORKDIR /app
COPY . .
# The reference host publishes Managed settings through its file provider.
RUN mkdir -p /app/monica-configuration && chown "$APP_UID" /app/monica-configuration
USER $APP_UID
ENTRYPOINT ["dotnet", "Monica.Reference.Api.dll"]
