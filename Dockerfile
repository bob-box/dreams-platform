FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["Borderland.Dreams.Web/Borderland.Dreams.Web.csproj", "Borderland.Dreams.Web/"]
RUN dotnet restore "Borderland.Dreams.Web/Borderland.Dreams.Web.csproj"

COPY . .
WORKDIR /src/Borderland.Dreams.Web
RUN dotnet publish "Borderland.Dreams.Web.csproj" --configuration Release --output /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS runtime
RUN apk add --no-cache icu-data-full icu-libs tzdata
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false
EXPOSE 8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Borderland.Dreams.Web.dll"]
