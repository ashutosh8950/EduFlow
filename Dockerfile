FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["src/EduFlow.Application/EduFlow.Application.csproj", "src/EduFlow.Application/"]
COPY ["src/EduFlow.Infrastructure/EduFlow.Infrastructure.csproj", "src/EduFlow.Infrastructure/"]
COPY ["src/EduFlow.Web/EduFlow.Web.csproj", "src/EduFlow.Web/"]
RUN dotnet restore "src/EduFlow.Web/EduFlow.Web.csproj"

COPY . .
WORKDIR "/src/src/EduFlow.Web"
RUN dotnet publish "EduFlow.Web.csproj" -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .
RUN mkdir -p /app/App_Data/emails /home/app/.aspnet/DataProtection-Keys \
    && chown -R app:app /app/App_Data /home/app/.aspnet

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "EduFlow.Web.dll"]
