# syntax=docker/dockerfile:1
# Exact version and content: a rebuild gets the same image. To update, change the version and its sha256 together.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet publish src/StudentSync.Web/StudentSync.Web.csproj -c Release -o /app --nologo

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS runtime
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /app/storage /app/keys /app/sessions && chown -R $APP_UID /app/storage /app/keys /app/sessions
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080 \
    DataProtection__KeysPath=/app/keys \
    Sessions__StorePath=/app/sessions
EXPOSE 8080
ENTRYPOINT ["dotnet", "StudentSync.Web.dll"]
