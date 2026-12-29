FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /app
COPY global.json ./
COPY src/ src/
RUN dotnet publish src/BuyAndCook.Web/BuyAndCook.Web.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
# Render mounts secret files readable by group 1000.
RUN (getent group 1000 || groupadd -g 1000 secrets) && usermod -a -G 1000 app
# TLS ends at the host's proxy: trust its X-Forwarded-For and X-Forwarded-Proto.
ENV ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
USER app
# Render passes the port in PORT.
ENTRYPOINT ["/bin/sh", "-c", "ASPNETCORE_HTTP_PORTS=${PORT:-8080} exec dotnet BuyAndCook.Web.dll"]
