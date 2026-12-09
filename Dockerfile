# Web host image (Blazor Server + Hangfire). Built by docker compose (or Coolify) from docker-compose.yml.
# Base images are pinned by digest so a build is reproducible; Dependabot proposes the new digest every week.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/DotFoundry.Host.Web -c Release -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7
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
