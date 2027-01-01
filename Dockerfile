FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY global.json nuget.config Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/OrderProcessing/OrderProcessing.csproj src/OrderProcessing/
RUN dotnet restore src/OrderProcessing/OrderProcessing.csproj
COPY src/OrderProcessing/ src/OrderProcessing/
RUN dotnet publish src/OrderProcessing/OrderProcessing.csproj --configuration Release --no-restore \
      -p:UseAppHost=false --output /app
# The image that runs the application has no shell, so the folder of the system log is made here. A new volume takes over
# its owner. Otherwise it would belong to root, and the application could not write its log.
RUN mkdir /logs

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app ./
COPY --from=build --chown=app:app /logs /logs
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_EnableDiagnostics=0 \
    LogFolder=/logs
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "OrderProcessing.dll"]
