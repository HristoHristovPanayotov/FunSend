# FunSend - build and run in a container.
#
# Two stages so the image that ships carries the runtime and the published
# output, not the SDK, the sources or the NuGet cache.

# --- Build ------------------------------------------------------------------

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# The project files first, on their own. They change far less often than the
# code, so this layer and the restore below stay cached while the sources move.
COPY global.json Directory.Build.props ./
COPY src/FunSend.Data/FunSend.Data.csproj src/FunSend.Data/
COPY src/FunSend.Services/FunSend.Services.csproj src/FunSend.Services/
COPY src/FunSend.Web/FunSend.Web.csproj src/FunSend.Web/

RUN dotnet restore src/FunSend.Web/FunSend.Web.csproj

COPY src/ src/

RUN dotnet publish src/FunSend.Web/FunSend.Web.csproj \
    --configuration Release \
    --no-restore \
    --output /app

# --- Run --------------------------------------------------------------------

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

# Not root. A video platform writes files it was handed by strangers, which is
# the last place to be running as a user that can rewrite the application.
RUN adduser --system --group --no-create-home funsend

COPY --from=build /app ./

# Uploads live outside wwwroot and have to survive a new container, so this is
# the directory to mount a volume on.
RUN mkdir -p /app/App_Data/videos /app/wwwroot/uploads/avatars \
    && chown -R funsend:funsend /app/App_Data /app/wwwroot/uploads

USER funsend

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

# No HEALTHCHECK here on purpose. The runtime image carries no curl or wget,
# and adding a package just to call an endpoint is the wrong trade: the
# application already answers GET /health, which checks the database, and
# every orchestrator worth deploying to polls an HTTP endpoint itself.
# docker-compose.yml does exactly that.

ENTRYPOINT ["dotnet", "FunSend.Web.dll"]
