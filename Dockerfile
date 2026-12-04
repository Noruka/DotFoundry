# Web host image (Blazor Server + Hangfire). Built by docker compose (or Coolify) from docker-compose.yml.
# Base images are pinned by digest so a build is reproducible; Dependabot proposes the new digest every week.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
WORKDIR /src
# false builds the host without the optional Dynasoft Hub integration (docs/autoalojamiento.md); true changes nothing
# unless DotFoundry__Identity__Mode is Hub.
ARG DOTFOUNDRY_HUB=true
COPY . .
RUN dotnet publish src/DotFoundry.Host.Web -c Release -o /app /p:UseAppHost=false /p:DotFoundryHub=$DOTFOUNDRY_HUB

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5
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
