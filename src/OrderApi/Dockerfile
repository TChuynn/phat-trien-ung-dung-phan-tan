FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Contracts/ src/Contracts/
COPY src/Persistence/ src/Persistence/
COPY src/OrderApi/ src/OrderApi/
RUN dotnet publish src/OrderApi/OrderApi.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "OrderApi.dll"]
