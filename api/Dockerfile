FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY api/GravirGlyph.Api.csproj api/
RUN dotnet restore api/GravirGlyph.Api.csproj
COPY api/ api/
COPY glyphs/glyph-set.json glyphs/glyph-set.json
RUN dotnet publish api/GravirGlyph.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY glyphs/glyph-set.json /app/glyphs/glyph-set.json
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "GravirGlyph.Api.dll"]
