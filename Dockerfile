# syntax=docker/dockerfile:1
# Hour Report: build frontend (Vite) + backend (.NET 8) thành 1 image, chạy cổng 8080.

# ---- 1. Frontend ----
FROM node:22-alpine AS web
WORKDIR /src
COPY hour-report-fe/package.json hour-report-fe/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY hour-report-fe/ ./
RUN npx vite build --outDir /out --emptyOutDir

# ---- 2. Backend ----
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY HourReport/HourReport.API/HourReport.API.csproj HourReport/HourReport.API/
RUN dotnet restore HourReport/HourReport.API/HourReport.API.csproj
COPY HourReport/HourReport.API/ HourReport/HourReport.API/
RUN dotnet publish HourReport/HourReport.API/HourReport.API.csproj -c Release -o /app --no-restore /p:UseAppHost=false

# ---- 3. Runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    TZ=Asia/Ho_Chi_Minh \
    HourReport__TimeZoneId=Asia/Ho_Chi_Minh
COPY --from=build /app ./
COPY --from=web /out ./wwwroot
# Data/: báo cáo (reports/*.json), cài đặt mail (settings.json), khóa mã hóa mật khẩu (keys/) → mount volume.
RUN mkdir -p /app/Data && chown -R $APP_UID /app/Data
USER $APP_UID
VOLUME /app/Data
EXPOSE 8080
HEALTHCHECK --interval=1m --timeout=5s --start-period=20s \
  CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080' || exit 1
ENTRYPOINT ["dotnet", "HourReport.API.dll"]
