FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY core/ core/
COPY server/ server/
RUN dotnet publish server/Microtok.Server.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
RUN mkdir /data && chown $APP_UID /data
ENV MICROTOK_DATA=/data
USER $APP_UID
HEALTHCHECK --interval=60s --start-period=30s --start-interval=2s --retries=3 CMD ["dotnet", "Microtok.Server.dll", "health"]
# Listens on 8080, the image's default.
ENTRYPOINT ["dotnet", "Microtok.Server.dll"]
