# The device card this plugin delivers (see docs/plugin-ui.md): built from ui/ against the shared
# card SDK and embedded into the worker assembly by the .NET stage below. The folders keep their
# repository layout because ui/vite.config.ts reaches the SDK by relative path.
FROM node:22-alpine AS ui
WORKDIR /repo
COPY frontend/plugin-sdk/ frontend/plugin-sdk/
COPY src/Vidar.Communication.Bambu/ui/package.json src/Vidar.Communication.Bambu/ui/package-lock.json src/Vidar.Communication.Bambu/ui/
RUN cd src/Vidar.Communication.Bambu/ui && npm ci
COPY src/Vidar.Communication.Bambu/ui/ src/Vidar.Communication.Bambu/ui/
RUN cd src/Vidar.Communication.Bambu/ui && npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props .
COPY src/Vidar.Core/Vidar.Core.csproj src/Vidar.Core/
COPY src/Vidar.Communication.Bambu/Vidar.Communication.Bambu.csproj src/Vidar.Communication.Bambu/
RUN dotnet restore src/Vidar.Communication.Bambu/Vidar.Communication.Bambu.csproj
COPY src/Vidar.Core/ src/Vidar.Core/
COPY src/Vidar.Communication.Bambu/ src/Vidar.Communication.Bambu/
COPY --from=ui /repo/src/Vidar.Communication.Bambu/ui/dist/ src/Vidar.Communication.Bambu/ui/dist/
RUN dotnet publish src/Vidar.Communication.Bambu/Vidar.Communication.Bambu.csproj -c Release -o /app
FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "Vidar.Communication.Bambu.dll"]
