FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY publish/ .
ENV ASPNETCORE_ENVIRONMENT=Hosted
USER $APP_UID
ENTRYPOINT ["dotnet", "AgentTeam.Api.dll"]
