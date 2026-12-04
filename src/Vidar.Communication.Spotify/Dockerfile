# The device card this plugin delivers (see docs/plugin-ui.md): built from ui/ against the shared
# card SDK and embedded into the worker assembly by the .NET stage below. The folders keep their
# repository layout because ui/vite.config.ts reaches the SDK by relative path.
FROM node:22-alpine AS ui
WORKDIR /repo
COPY frontend/plugin-sdk/ frontend/plugin-sdk/
COPY src/Vidar.Communication.Spotify/ui/package.json src/Vidar.Communication.Spotify/ui/package-lock.json src/Vidar.Communication.Spotify/ui/
RUN cd src/Vidar.Communication.Spotify/ui && npm ci
COPY src/Vidar.Communication.Spotify/ui/ src/Vidar.Communication.Spotify/ui/
RUN cd src/Vidar.Communication.Spotify/ui && npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props .
COPY src/Vidar.Core/Vidar.Core.csproj src/Vidar.Core/
COPY src/Vidar.Communication.Spotify/Vidar.Communication.Spotify.csproj src/Vidar.Communication.Spotify/
RUN dotnet restore src/Vidar.Communication.Spotify/Vidar.Communication.Spotify.csproj
COPY src/Vidar.Core/ src/Vidar.Core/
COPY src/Vidar.Communication.Spotify/ src/Vidar.Communication.Spotify/
COPY --from=ui /repo/src/Vidar.Communication.Spotify/ui/dist/ src/Vidar.Communication.Spotify/ui/dist/
RUN dotnet publish src/Vidar.Communication.Spotify/Vidar.Communication.Spotify.csproj -c Release -o /app
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "Vidar.Communication.Spotify.dll"]
