# P2PNet 서버 (로비 REST :8080/tcp, UDP 제어/Relay/NAT 중개 :9050/udp)
#
#   docker build -t p2pnet-server .
#   docker run --rm -p 8080:8080/tcp -p 9050:9050/udp --env-file .env p2pnet-server
#
# 서버는 dotnet/P2PNet.Protocol을 참조하고, 그 소스는 Unity 패키지(Runtime/Protocol)에 있으므로 저장소 루트를 빌드 컨텍스트로 씁니다.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# 1) 복원: 프로젝트 파일만 먼저 복사해서 패키지 레이어를 캐시합니다.
COPY Directory.Build.props Directory.Packages.props ./
COPY dotnet/P2PNet.Protocol/P2PNet.Protocol.csproj dotnet/P2PNet.Protocol/
COPY server/src/P2PNet.Server/P2PNet.Server.csproj server/src/P2PNet.Server/
RUN dotnet restore server/src/P2PNet.Server/P2PNet.Server.csproj

# 2) 빌드: 서버와 공유 프로토콜 소스만 복사합니다.
COPY unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/ unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/
COPY dotnet/P2PNet.Protocol/ dotnet/P2PNet.Protocol/
COPY server/src/P2PNet.Server/ server/src/P2PNet.Server/
RUN dotnet publish server/src/P2PNet.Server/P2PNet.Server.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./

# Production 기본값. 비밀값(Auth__JwtSigningKey)은 이미지에 넣지 않고 실행할 때 환경변수로 줍니다.
ENV ASPNETCORE_ENVIRONMENT=Production \
    Urls=http://0.0.0.0:8080 \
    Udp__Port=9050

EXPOSE 8080/tcp
EXPOSE 9050/udp

# aspnet 이미지에 들어 있는 non-root 사용자(app, UID 1654). 두 포트 모두 1024보다 커서 권한이 필요 없습니다.
USER $APP_UID

ENTRYPOINT ["dotnet", "P2PNet.Server.dll"]
