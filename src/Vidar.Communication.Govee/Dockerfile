FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props .
COPY src/Vidar.Core/Vidar.Core.csproj src/Vidar.Core/
COPY src/Vidar.Communication.Govee/Vidar.Communication.Govee.csproj src/Vidar.Communication.Govee/
RUN dotnet restore src/Vidar.Communication.Govee/Vidar.Communication.Govee.csproj
COPY src/Vidar.Core/ src/Vidar.Core/
COPY src/Vidar.Communication.Govee/ src/Vidar.Communication.Govee/
RUN dotnet publish src/Vidar.Communication.Govee/Vidar.Communication.Govee.csproj -c Release -o /app
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "Vidar.Communication.Govee.dll"]
