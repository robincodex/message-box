# 在仓库根目录构建：docker build -f src/MessageBox.Server/Dockerfile .
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

COPY src/ClientPackages.props src/package-icon.png src/
COPY src/RobinCode.MessageBox.Client/RobinCode.MessageBox.Client.csproj src/RobinCode.MessageBox.Client/
COPY src/MessageBox.Core/MessageBox.Core.csproj src/MessageBox.Core/
COPY src/MessageBox.Server/MessageBox.Server.csproj src/MessageBox.Server/
RUN dotnet restore src/MessageBox.Server/MessageBox.Server.csproj -a $TARGETARCH

COPY src/RobinCode.MessageBox.Client/ src/RobinCode.MessageBox.Client/
COPY src/MessageBox.Core/ src/MessageBox.Core/
COPY src/MessageBox.Server/ src/MessageBox.Server/
RUN dotnet publish src/MessageBox.Server/MessageBox.Server.csproj -c Release -a $TARGETARCH --no-restore -o /app \
    && mkdir /data

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY --from=build --chown=$APP_UID /data /data
ENV MESSAGEBOX_DB_PATH=/data/messagebox.db
VOLUME /data
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "MessageBox.Server.dll"]
