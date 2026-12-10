FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY ["src/Ledger.Api/Ledger.Api.csproj", "src/Ledger.Api/"]
RUN dotnet restore "src/Ledger.Api/Ledger.Api.csproj"

COPY . .
RUN dotnet publish "src/Ledger.Api/Ledger.Api.csproj" \
    -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
COPY --from=build /app/publish .

USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Ledger.Api.dll"]