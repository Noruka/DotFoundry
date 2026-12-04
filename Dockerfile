# Imagen del host web (Blazor Server + Hangfire). La construye docker compose (o Coolify) desde docker-compose.yml.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# false compila el host sin la integración opcional con Dynasoft Hub (docs/autoalojamiento.md); con true no cambia nada
# mientras DotFoundry__Identity__Mode no sea Hub.
ARG DOTFOUNDRY_HUB=true
COPY . .
RUN dotnet publish src/DotFoundry.Host.Web -c Release -o /app /p:UseAppHost=false /p:DotFoundryHub=$DOTFOUNDRY_HUB

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# El proxy (Coolify o Caddy, ver deploy/) termina el TLS y reenvía por HTTP; con las cabeceras X-Forwarded-* la app sabe que la petición era https.
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
EXPOSE 8080
# Carpetas de claves y de archivos (volúmenes dotfoundry-keys y dotfoundry-files en el compose): tiene que poder escribirlas el
# usuario sin privilegios de la imagen.
RUN mkdir -p /app/keys /app/files && chown $APP_UID /app/keys /app/files
USER $APP_UID
ENTRYPOINT ["dotnet", "DotFoundry.Host.Web.dll"]
