FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props .
COPY src/Vidar.Core/Vidar.Core.csproj src/Vidar.Core/
COPY src/Vidar.Communication.CalDav/Vidar.Communication.CalDav.csproj src/Vidar.Communication.CalDav/
RUN dotnet restore src/Vidar.Communication.CalDav/Vidar.Communication.CalDav.csproj
COPY src/Vidar.Core/ src/Vidar.Core/
COPY src/Vidar.Communication.CalDav/ src/Vidar.Communication.CalDav/
RUN dotnet publish src/Vidar.Communication.CalDav/Vidar.Communication.CalDav.csproj -c Release -o /app
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "Vidar.Communication.CalDav.dll"]
