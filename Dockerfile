FROM node:24-bookworm-slim@sha256:c86ecead9e55a5210ac1727de38a4ca840bf03dcaf34dc9749addbf383b1920c AS web
WORKDIR /web
COPY src/Showcase.Web/package*.json ./
RUN npm ci
COPY src/Showcase.Web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:de4fe90a98845d75910b9769662465c84de1a934665c431279d1382b2bddc02b AS dotnet
WORKDIR /source

FROM dotnet AS build
COPY src/Showcase.Api/Showcase.Api.csproj src/Showcase.Api/packages.lock.json ./src/Showcase.Api/
RUN dotnet restore src/Showcase.Api/Showcase.Api.csproj --locked-mode
COPY src/Showcase.Api/ ./src/Showcase.Api/
RUN dotnet publish src/Showcase.Api/Showcase.Api.csproj --no-restore -c Release -o /publish
COPY --from=web /web/dist /publish/wwwroot

FROM dotnet AS hosted
COPY src/Showcase.Hosted/Showcase.Hosted.csproj src/Showcase.Hosted/packages.lock.json ./src/Showcase.Hosted/
RUN dotnet restore src/Showcase.Hosted/Showcase.Hosted.csproj -r linux-x64 --locked-mode
COPY src/Showcase.Hosted/ ./src/Showcase.Hosted/
RUN dotnet publish src/Showcase.Hosted/Showcase.Hosted.csproj --no-restore -c Release -r linux-x64 --self-contained false -o /hosted

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:de0ee358cdd672f7017a003bed21e9ac9ed48a27c922a59b18175b6e82fa7fee
WORKDIR /app
COPY --from=build /publish ./
COPY --from=hosted /hosted /hosted
ENV ASPNETCORE_HTTP_PORTS=8080
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Showcase.Api.dll"]
