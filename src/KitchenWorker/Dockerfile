FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Contracts/ src/Contracts/
COPY src/Persistence/ src/Persistence/
COPY src/KitchenWorker/ src/KitchenWorker/
RUN dotnet publish src/KitchenWorker/KitchenWorker.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "KitchenWorker.dll"]
