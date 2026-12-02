# DP World DocuFlow — image de production (Render, ou tout hôte Docker).
# Construction en deux étapes : SDK .NET 10 pour compiler, runtime ASP.NET seul pour exécuter.
# Les librairies front (htmx, Alpine, TipTap, Chart.js, polices, icônes) sont déjà dans wwwroot : pas de Node ici.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restauration à part : mise en cache tant que le .csproj ne change pas.
COPY HSSE/HSSE.csproj HSSE/
RUN dotnet restore HSSE/HSSE.csproj

COPY HSSE/ HSSE/
RUN dotnet publish HSSE/HSSE.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# QuestPDF (moteur Skia) s'appuie sur fontconfig pour les polices.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libfontconfig1 \
    && rm -rf /var/lib/apt/lists/*

ENV ASPNETCORE_ENVIRONMENT=Demo \
    DOTNET_RUNNING_IN_CONTAINER=true \
    TZ=Africa/Dakar

COPY --from=build /app/publish .

# Utilisateur non root fourni par les images .NET.
USER $APP_UID

# Render impose le port via $PORT (lu au démarrage par Program.cs) ; 8080 par défaut ailleurs.
EXPOSE 8080
ENTRYPOINT ["dotnet", "HSSE.dll"]
