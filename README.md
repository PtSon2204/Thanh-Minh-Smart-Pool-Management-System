# Thanh Minh Smart Pool Management System

> Hệ thống quản lý bể bơi Thanh Minh — nền tảng web hỗ trợ vận hành bể bơi, quản lý dịch vụ và lịch học, kiểm soát ra vào, theo dõi an toàn.

## Tổng quan

SmartPool kết nối các quy trình vận hành bể bơi trên một nền tảng gồm **ASP.NET Core Web API** và **React SPA**. Nhân viên quản lý vé, lớp học, nhân sự, thiết bị và chất lượng nước; khách hàng có thể xem dịch vụ, mua vé, đăng ký lớp học và theo dõi giao dịch. Hệ thống cũng hỗ trợ thông báo realtime và giám sát an toàn camera bằng AI khi được cấu hình.

## Điểm nổi bật

- **Nhiều vai trò:** giao diện và quyền hạn dành cho khách hàng, quản trị viên, nhân viên bán vé, cứu hộ và huấn luyện viên.
- **Quản lý vận hành:** xử lý vé, thanh toán, dịch vụ cho thuê, lớp học bơi, ca làm việc và tác vụ kiểm tra hồ bơi.
- **Theo dõi an toàn:** quản lý camera, cảnh báo và ngưỡng rủi ro; có thể bật worker Python/ONNX để phân tích luồng camera trực tiếp.
- **Realtime:** gửi thông báo qua SignalR.
- **Tích hợp dịch vụ:** SePay cho callback thanh toán, Google để xác thực, Cloudinary cho lưu trữ ảnh/tài liệu và email qua Brevo hoặc SMTP.

## Chức năng chính

| Nhóm | Mô tả |
|---|---|
| Tài khoản và phân quyền | Đăng ký, đăng nhập, hồ sơ người dùng, vai trò và quyền truy cập. |
| Vé và ra vào | Quản lý loại vé, bán vé tại quầy hoặc trực tuyến, thanh toán và lịch sử vào bể. |
| Dịch vụ và thuê | Quản lý dịch vụ, yêu cầu thuê, thanh toán và theo dõi giao dịch thuê. |
| Lớp học bơi | Danh mục lớp, đăng ký học, quản lý huấn luyện viên, buổi học và điểm danh. |
| Nhân sự | Hồ sơ, onboarding, ca làm việc, lịch, hợp đồng và chấm công QR. |
| Thiết bị và chất lượng nước | Quản lý thiết bị, kiểm tra định kỳ, nhật ký chất lượng nước và tác vụ vận hành theo lịch. |
| An toàn hồ bơi | Camera RTSP/WebRTC, cảnh báo sự cố, cấu hình ngưỡng và phân tích camera live bằng AI tùy cấu hình. |
| Báo cáo và thông báo | Thống kê vận hành và thông báo trong ứng dụng/realtime. |

## Vai trò người dùng

| Vai trò | Nghiệp vụ chính |
|---|---|
| `CUSTOMER` | Mua vé, sử dụng dịch vụ, đăng ký lớp học và quản lý hồ sơ cá nhân. |
| `ADMIN` | Quản trị hệ thống, người dùng, phân quyền, nhân sự, vận hành và báo cáo. |
| `SALES` | Bán vé, hỗ trợ thanh toán và quản lý một số dịch vụ bán hàng. |
| `LIFEGUARD` | Theo dõi an toàn, xử lý cảnh báo và thực hiện nhiệm vụ vận hành được phân công. |
| `COACH` | Quản lý lớp học, buổi học và điểm danh học viên. |

## Công nghệ

| Tầng | Công nghệ |
|---|---|
| Backend | C#, .NET 8, ASP.NET Core Web API, MediatR |
| Frontend | React 19, JavaScript, Vite, React Router |
| Truy vấn và trạng thái frontend | TanStack Query, Zustand, Axios, Ant Design |
| Persistence | Entity Framework Core, PostgreSQL/Npgsql |
| Cache và trạng thái ngắn hạn | Redis |
| Realtime | ASP.NET Core SignalR |
| Giám sát AI tùy chọn | Python, ONNX Runtime, RTSP/WebRTC |
| Kiểm thử | xUnit, Node.js test runner |
| CI | GitHub Actions |

## Kiến trúc

Backend được chia thành bốn project: `SmartPool.Domain` chứa mô hình nghiệp vụ; `SmartPool.Application` chứa use case và các hợp đồng; `SmartPool.Infrastructure` triển khai persistence, tích hợp dịch vụ và background workers; `SmartPool.API` cung cấp HTTP API, xác thực, phân quyền và SignalR hub.

Frontend tổ chức theo routes, layouts, pages và feature modules. Các trang gọi API qua client dùng chung; TanStack Query quản lý dữ liệu từ server, Zustand lưu một số trạng thái phía client.

Xem chi tiết ở [ARCHITECTURE.md](ARCHITECTURE.md). Hướng dẫn triển khai môi trường ở [docs/deployment.md](docs/deployment.md).

## Chạy local

### Yêu cầu

- .NET 8 SDK
- Node.js 20 và npm
- PostgreSQL và Redis
- Python, FFmpeg và model ONNX nếu muốn bật tính năng giám sát camera AI

### 1. Cấu hình dịch vụ

Tạo cấu hình backend từ `backend/src/SmartPool.API/.env.example` và frontend từ `frontend/thanh-minh-smart-pool/.env.example`. Điền chuỗi kết nối PostgreSQL/Redis, JWT secret, CORS origin và thông tin tích hợp cần dùng. Không commit `.env` hoặc khóa bí mật.

Repository có compose PostgreSQL/Redis cho phát triển và kiểm thử:

```sh
docker compose -f "docker db/docker-compose.yml" up -d
```

AI camera là tùy chọn. Chỉ bật `SafetyMonitoring__Enabled` khi đã cấu hình Python worker, model và các phụ thuộc camera cần thiết.

### 2. Tạo/cập nhật database

Chạy từ thư mục gốc repository:

```sh
dotnet ef database update --project backend/src/SmartPool.Infrastructure --startup-project backend/src/SmartPool.API
```

### 3. Chạy backend

```sh
dotnet run --project backend/src/SmartPool.API
```

Swagger khả dụng trong môi trường Development. Health check: `GET /health`.

### 4. Chạy frontend

```sh
cd frontend/thanh-minh-smart-pool
npm ci
npm run dev
```

Vite chạy tại `http://localhost:5173`. Cấu hình `VITE_API_BASE_URL` và `VITE_SIGNALR_HUB_URL` để trỏ tới backend đang chạy.

## Kiểm thử và build

Vị trí code kiểm thử (chỉ tách riêng test thuộc luồng giám sát an toàn; test các luồng khác giữ nguyên vị trí):

- `backend/tests/SmartPool.UnitTests` và `backend/tests/SmartPool.IntegrationTests`: kiểm thử backend .NET.
- `backend/tests/ai/unit`: kiểm thử logic tracking; `backend/tests/ai/integration`: kiểm thử worker với model thật; `backend/tests/ai/fixtures`: dữ liệu đầu vào cố định cho test.
- `frontend/thanh-minh-smart-pool/tests/unit`: kiểm thử giám sát an toàn, gồm safety, danh sách camera, vòng đời trình phát camera và kết nối SignalR; `tests/support`: tiện ích hỗ trợ các test này. Test các chức năng khác vẫn nằm trong `src` như trước.
- `frontend/thanh-minh-smart-pool/tests/manual/camera-clock-test.html`: trang kiểm tra thủ công độ trễ camera. Khi Vite đang chạy, mở `/tests/manual/camera-clock-test.html`. Trang kiểm tra QR giữ nguyên ở `/qr-fallback-capability-check.html`.

Backend:

```sh
dotnet build backend/SmartPoolManagementSystem.sln
dotnet test backend/SmartPoolManagementSystem.sln
```

AI (chạy từ thư mục gốc, dùng môi trường Python đã cài thư viện AI; integration cần model V7 và OpenCV):

```sh
python -B -m unittest discover -s backend/tests/ai -p "test_*.py" -v
```

Frontend:

```sh
cd frontend/thanh-minh-smart-pool
npm test
npm run lint
npm run build
```

## Docker và triển khai

Backend có Dockerfile tại `backend/Dockerfile`. Compose trong `docker db/` chỉ khởi chạy PostgreSQL và Redis phục vụ phát triển/kiểm thử, không khởi chạy toàn bộ ứng dụng. Hướng dẫn triển khai frontend, backend và cấu hình dịch vụ ngoài được ghi trong [docs/deployment.md](docs/deployment.md).

## Người đóng góp
- Pham The Son
- docong2708
- lamnguyen231
- Ducleminh524
- ngdung80

## Giấy phép

Repository hiện chưa có tệp `LICENSE`; quyền sử dụng và phân phối chưa được công bố trong mã nguồn.
