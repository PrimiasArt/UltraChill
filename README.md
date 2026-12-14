# UltraChill

Ứng dụng điều khiển máy tính từ xa cá nhân (.NET 8 WPF + Windows Service) với bảo mật cao, chống tắt trái phép và tự động cập nhật qua GitHub Releases.

## Tính năng nổi bật

- **Mã hóa đầu cuối (E2EE):** Bắt tay ECDH P-256 + xác thực danh tính ECDSA P-256 hai chiều, mã hóa toàn bộ dữ liệu bằng **AES-256-GCM** kèm bộ đếm chống replay.
- **Chống tắt app trái phép (Watchdog Service):** `UltraChill.Service` chạy ở Session 0 (`LocalSystem`), tự động khởi chạy và hồi sinh `UltraChill.App --host-agent` trong vòng 1 giây nếu bị tắt. Hỗ trợ điều khiển cả màn hình UAC và Lock Screen (`Winlogon`).
- **Bảo vệ Master PIN:** Băm PBKDF2-SHA256 (120.000 vòng); yêu cầu Master PIN khi thoát app, thay đổi thiết lập bảo mật hoặc kết nối từ thiết bị chưa có trong Whitelist.
- **Khóa chuột/phím vật lý (Block Input):** Chặn thao tác vật lý trên máy từ xa bằng low-level hook nhưng vẫn cho phép thao tác điều khiển từ xa đi qua.
- **Làm tối màn hình (Blank Screen):** Che màn hình máy bị điều khiển bằng `WDA_EXCLUDEFROMCAPTURE` — người ngồi trước máy chỉ thấy màn hình đen trong khi người điều khiển vẫn thấy toàn bộ desktop.
- **Tự động cập nhật (Auto-Update):** Kiểm tra và tải bản phát hành mới trực tiếp từ GitHub Releases (`PrimiasArt/UltraChill`).

## Cài đặt & Sử dụng

### Chạy trực tiếp
Mở `UltraChill.App.exe` (không cần cài thêm .NET nếu dùng bản self-contained `win-x64`).

### Cài đặt chế độ Windows Service (Khuyến nghị cho máy bị điều khiển)
Mở PowerShell với quyền **Administrator** và chạy:
```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\install-service.ps1
```

### Build từ mã nguồn
```powershell
dotnet test UltraChill.sln
dotnet publish src/UltraChill.App/UltraChill.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist/UltraChill-v1.0.0-win-x64
```
