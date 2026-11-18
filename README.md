# Hour Report

Ứng dụng web nhỏ để **nhập và gửi báo cáo giờ (Hour Report)** qua email GroupWare của K-System.
Mỗi ngày có 8 khung giờ (09H → 17H, nghỉ trưa 12:00–13:00). Mỗi báo cáo gửi kèm file Excel **cộng dồn** từ đầu ngày
đến giờ đó, đúng mẫu `Hour_Report_{Team}_{Employee}_{yyyyMMdd}_{HH}H.xlsx`.

```
Hour_Report_DevHCM_VoQuocAn_20261113_17H.xlsx
```

---

## Tính năng

**Nhập liệu**
- Bảng tính nhập trực tiếp kiểu Excel, 7 cột đúng mẫu: `ReportDate`, `Report time`, `Starting time`, `Job Content`,
  `Completed Y/N`, `Completing time`, `Remark`.
- Phím tắt: Enter / ↑ ↓ di chuyển, Alt+Enter xuống dòng trong ô, Ctrl+S lưu, Ctrl+D lấy nội dung ô phía trên.
- Dán (Ctrl+V) vùng copy từ Excel, kể cả nguyên dòng có cột `ReportDate` / `Report time` (tự khớp theo giờ).
- Kéo ô vuông ở góc ô (fill handle) để chép nội dung xuống nhiều dòng; nhấp đúp để điền tới dòng cuối.
- Nhập file Excel mẫu, nút **Xóa nội dung** (có Hoàn tác).
- Hai kiểu xem: **Bảng tính** và **Theo giờ** (timeline). Giao diện sáng / tối / theo hệ thống.

**Gửi mail**
- Gửi tay từng giờ (tab Theo giờ), **Gửi tất cả** (các giờ chưa gửi), **Gửi lại tất cả** (kể cả giờ đã gửi).
- Tiêu đề, nội dung mail và tên file đính kèm cùng dạng `Hour_Report_{Team}_{Employee}_{yyyyMMdd}_{HH}H`.
- CC về chính mình: không CC / chỉ báo cáo cuối ngày (17H) / cả 8 báo cáo.
- Lưu bản sao vào thư mục **Sent** của hộp thư qua IMAP (SMTP không tự lưu), giống Outlook.
- Thông báo lỗi rõ ràng: sai cổng, lỗi SSL, sai mật khẩu, người nhận không tồn tại…

**File Excel**
- Ghi theo đúng cấu trúc file mẫu (Apache POI): Arial 11, kẻ khung, căn lề, độ rộng cột như mẫu, mọi ô kiểu Text.
- Không dùng ClosedXML để ghi vì trình xem trước của GroupWare (Hanbiro) không đọc được file đó.

**Người dùng**
- Mỗi trình duyệt là 1 người gửi, nhận diện bằng cookie `hour-user` (HttpOnly).
- Cài đặt mail (nhóm, tên nhân viên, email, mật khẩu, người nhận, CC) và báo cáo **riêng cho từng người**.
- Mất cookie (đổi máy, xóa cookie) → cài đặt lại; nhập tên đã có thì ghi đè cài đặt và thấy lại báo cáo cũ.
- Mật khẩu mail mã hóa bằng ASP.NET Data Protection (trên Windows thêm DPAPI).

---

## Công nghệ

| Phần | Công nghệ |
|---|---|
| Backend | .NET 8 Web API, MailKit (SMTP + IMAP), ClosedXML (đọc file nhập), ASP.NET Data Protection |
| Frontend | React 18 + Vite 5, không thư viện UI |
| Lưu trữ | File JSON (không cần database) |
| Triển khai | Docker (1 image chứa cả frontend + backend), cổng 8080 |

## Cấu trúc thư mục

```
hour-report/
├─ HourReport/HourReport.API/        # Backend .NET 8
│  ├─ Controllers/                   # ReportsController, SettingsController
│  ├─ Models/                        # HourReportOptions, ReportModels, SettingsModels
│  ├─ Services/
│  │  ├─ ReportStore.cs              # Đọc/ghi báo cáo JSON theo người dùng
│  │  ├─ SettingsStore.cs            # Cài đặt mail theo người dùng (cookie), mã hóa mật khẩu
│  │  ├─ ExcelService.cs             # Dựng dữ liệu Excel cộng dồn, đọc file nhập
│  │  ├─ XlsxTemplateWriter.cs       # Ghi .xlsx đúng cấu trúc file mẫu
│  │  ├─ MailService.cs              # Gửi SMTP, lưu Sent qua IMAP, CC về mình
│  │  ├─ ReportSendService.cs        # Gửi 1 giờ / gửi tất cả, ghi trạng thái
│  │  └─ ReportClock.cs              # Giờ GMT+7 không phụ thuộc máy chủ
│  └─ appsettings.json
├─ hour-report-fe/                   # Frontend React + Vite
│  └─ src/ (App.jsx, components/SheetView.jsx, SettingsPanel.jsx, ...)
├─ Data/                             # File Excel mẫu
├─ deploy/                           # Script build image + cập nhật server
├─ Dockerfile
├─ docker-compose.yml                # Dùng trên máy dev (build từ source)
└─ docker-compose.server.yml         # Dùng trên server (chỉ chạy image đã load)
```

---

## Chạy ở máy dev

Yêu cầu: .NET 8 SDK, Node.js 20+.

**Backend** (cổng `https://localhost:7147`, `http://localhost:5103`):
```bash
cd HourReport/HourReport.API
dotnet run --launch-profile https
```

**Frontend** (cổng `http://localhost:5173`, gọi API qua proxy của Vite):
```bash
cd hour-report-fe
npm install
npm run dev
```

Mở http://localhost:5173 → hộp **Cài đặt người gửi** tự mở ở lần đầu.

> Chế độ thử, không gửi mail thật: đặt `HourReport:Mail:PickupFolder` (vd `pickup`) → mail được ghi thành file `.eml`.
> ```bash
> HourReport__Mail__PickupFolder=pickup dotnet run
> ```

## Cấu hình (`appsettings.json`)

```jsonc
"HourReport": {
  "Team": "DevHCM",                    // Nhóm mặc định (mỗi người sửa được trong Cài đặt mail)
  "TimeZoneId": "SE Asia Standard Time",
  "DataFolder": "Data",                // Nơi lưu báo cáo, cài đặt, khóa mã hóa
  "Slots": [                           // Các khung giờ báo cáo
    { "ReportTime": "09", "StartingTime": "08:00" },
    ...
    { "ReportTime": "17", "StartingTime": "16:00" }
  ],
  "Mail": {
    "Host": "gw.ksystem.vn", "Port": 465, "Security": "SslOnConnect",   // SMTP GroupWare
    "SubjectTemplate": "Hour_Report_{Team}_{Employee}_{Date}_{Hour}H",
    "PickupFolder": ""                 // Có giá trị = chế độ thử, ghi .eml thay vì gửi
  }
}
```

Mọi giá trị đều ghi đè được bằng biến môi trường, vd `HourReport__Team=BAHCM`.
Phần máy chủ SMTP/IMAP được ẩn trên giao diện; muốn đổi cho mọi người thì sửa ở đây.

### Cài đặt GroupWare

Trong GroupWare: **Mail › Settings › SMTP-POP3-IMAP › Use SMTP/IMAP = Enable**
(không đăng nhập quá 32 ngày sẽ bị tự tắt). SMTP `gw.ksystem.vn:465` (SSL), IMAP `gw.ksystem.vn:993` (SSL),
tài khoản = email + mật khẩu đăng nhập GroupWare (hoặc App password).

---

## Triển khai bằng Docker

**Máy dev** (có Docker Desktop):
```powershell
docker compose build
docker save hour-report:latest -o hour-report.tar
```

Chép `hour-report.tar` (và lần đầu: `docker-compose.server.yml` đổi tên thành `docker-compose.yml`) sang server,
vd `C:\HourReport`.

**Server:**
```powershell
docker load -i hour-report.tar
docker compose up -d --force-recreate
docker image prune -f      # tùy chọn: xóa image cũ
```

Mở `http://<server>:8080`. Hoặc dùng script có sẵn:
`deploy\build-image.ps1` (máy dev) và `update-server.ps1` (server).

**Dữ liệu** nằm trong volume `hour-report-data` (`/app/Data`), giữ nguyên khi cập nhật image.
Sao lưu / chuyển máy:
```powershell
# sao lưu
docker run --rm -v hourreport_hour-report-data:/data -v ${PWD}:/backup alpine tar czf /backup/hour-report-data.tgz -C /data .
# khôi phục (trên máy mới, trước khi up)
docker run --rm -v hourreport_hour-report-data:/data -v ${PWD}:/backup alpine sh -c "tar xzf /backup/hour-report-data.tgz -C /data && chown -R 1654:1654 /data"
```
(Tên volume theo tên thư mục chứa `docker-compose.yml`, xem bằng `docker volume ls`.)

Server cần ra được `gw.ksystem.vn` cổng **465** và **993**; mở cổng **8080** trên firewall nếu truy cập từ máy khác.

---

## Lưu trữ dữ liệu

```
Data/
├─ settings/{Employee}.json        # Cài đặt mail từng người (mật khẩu đã mã hóa)
├─ reports/{Employee}/yyyyMMdd.json# Báo cáo từng ngày + trạng thái gửi
└─ keys/                           # Khóa Data Protection (mất khóa = phải nhập lại mật khẩu)
```

## API

Người dùng hiện tại lấy từ cookie `hour-user`.

| Method | Đường dẫn | Mô tả |
|---|---|---|
| GET | `/api/config` | Nhóm, người dùng, khung giờ, người nhận, giờ server |
| GET / PUT | `/api/reports/{yyyy-MM-dd}` | Đọc / lưu báo cáo 1 ngày |
| POST | `/api/reports/{date}/send/{HH}` | Gửi báo cáo 1 giờ |
| POST | `/api/reports/{date}/send-all[?resend=true]` | Gửi các giờ chưa gửi / gửi lại tất cả |
| GET | `/api/reports/{date}/excel/{HH}` | Tải file Excel cộng dồn |
| POST | `/api/import` | Đọc file Excel mẫu (chưa lưu) |
| GET / PUT / DELETE | `/api/settings` | Cài đặt mail của người dùng hiện tại (PUT đặt cookie) |
| POST | `/api/settings/test` | Thử đăng nhập SMTP + IMAP, tìm thư mục Sent |

---

## Bảo mật — lưu ý

- Ứng dụng **không có đăng nhập**: người dùng chỉ được nhận diện bằng cookie. Ai sửa được cookie thành tên người khác
  sẽ xem được cài đặt (kể cả mật khẩu mail) và gửi báo cáo thay người đó.
- **Chỉ chạy trong mạng nội bộ / VPN.** Nếu cần mở ra ngoài, đặt reverse proxy có xác thực phía trước.
- Không commit thư mục `Data/` của backend (đã có trong `.gitignore`).

## Xử lý sự cố

| Lỗi | Nguyên nhân / cách xử lý |
|---|---|
| `Unable to parse status code returned by the server` | Sai cổng/kiểu bảo mật (SMTP phải là 465 SSL), hoặc phần mềm chặn cổng mail |
| `Auth Fail` / `Authentication failed` | Sai email/mật khẩu, hoặc chưa bật SMTP/IMAP trong GroupWare |
| `5.1.1 sorry, no mailbox here by that name (chkuser)` | Địa chỉ người nhận không tồn tại — sửa ô Gửi tới / CC |
| Gửi được nhưng "chưa lưu vào Sent" | IMAP 993 bị chặn hoặc không tìm thấy thư mục — nhập tên thư mục (vd `Sent Mail`) |
| `failed to connect to the docker API … docker_engine` | Docker Engine chưa chạy — mở Docker Desktop |
