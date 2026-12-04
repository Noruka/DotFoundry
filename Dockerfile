# Web host image (Blazor Server + Hangfire). Built by docker compose (or Coolify) from docker-compose.yml.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# false builds the host without the optional Dynasoft Hub integration (docs/autoalojamiento.md); true changes nothing
# unless DotFoundry__Identity__Mode is Hub.
ARG DOTFOUNDRY_HUB=true
COPY . .
RUN dotnet publish src/DotFoundry.Host.Web -c Release -o /app /p:UseAppHost=false /p:DotFoundryHub=$DOTFOUNDRY_HUB

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The proxy (Coolify or Caddy, see deploy/) terminates TLS and forwards over HTTP; X-Forwarded-* tells the app the request was https.
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
EXPOSE 8080
# Key and file folders (dotfoundry-keys and dotfoundry-files volumes in the compose file) must be writable by the
# image's unprivileged user.
RUN mkdir -p /app/keys /app/files && chown $APP_UID /app/keys /app/files
USER $APP_UID
ENTRYPOINT ["dotnet", "DotFoundry.Host.Web.dll"]
