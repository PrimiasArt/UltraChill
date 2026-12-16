# UltraChill — Tài Liệu Ngữ Cảnh Dự Án Đầy Đủ (`context.md`)

> **Mục đích file này:** Cung cấp toàn bộ ngữ cảnh kiến trúc, lịch sử kỹ thuật, cấu hình môi trường, các bẫy Win32 đã xử lý và quy trình build/release để AI hoặc lập trình viên ở hội thoại mới có thể tiếp tục phát triển ngay lập tức mà không mất thời gian dò lại từ đầu.

---

## 1. Bối Cảnh & Mục Tiêu Của Người Dùng

- **Lý do xây dựng:** Người dùng cần một phần mềm điều khiển từ xa giao diện và trải nghiệm tương tự **UltraViewer** để sử dụng cá nhân nhưng có **tính bảo mật cao và chống can thiệp tuyệt đối** (xuất phát từ sự cố đang điều khiển từ xa thì bị người ngồi tại máy kia tắt mất UltraViewer và không thể can thiệp lại).
- **Các yêu cầu cốt lõi đã triển khai:**
  1. **Công nghệ:** C# / `.NET 8` (`WPF` cho Desktop UI + `Windows Service` chạy quyền `LocalSystem` / `SYSTEM`).
  2. **Mạng kết nối:** Hoạt động trực tiếp qua **Tailscale / ZeroTier (VPN cá nhân)** hoặc **LAN** trên cổng mặc định `TCP 7890` (không phụ thuộc máy chủ trung gian bên thứ 3).
  3. **Bảo mật & Mã hóa đầu cuối (E2EE):**
     - Định danh thiết bị bằng khóa bất đối xứng **ECDSA P-256** (`Device ID` dạng `UC-XXXX-XXXX`).
     - Trao đổi khóa phiên **ECDH P-256** + chữ ký số 2 chiều -> dẫn xuất khóa đối xứng qua **HKDF-SHA256** -> mã hóa mọi gói tin bằng **AES-256-GCM** kèm bộ đếm đơn điệu 64-bit chống tấn công phát lại (replay attack).
     - Hỗ trợ **Whitelist Public Key** (kết nối tự động không cần nhập mật khẩu cho máy cá nhân tin cậy) và **Gán cứng ID & Mật khẩu cố định** (băm **PBKDF2-SHA256** 120.000 vòng).
  4. **Chống tắt app & Chống can thiệp vật lý:**
     - **Master PIN:** Bảo vệ không cho người ngồi tại máy bấm tắt cửa sổ App, dừng Host, tắt Service hay sửa cấu hình bảo mật.
     - **Windows Service Watchdog (`UltraChillService`):** Chạy ở Session 0 (`LocalSystem`), tự động khởi chạy tiến trình ngầm `--session-agent` dưới quyền `NT AUTHORITY\SYSTEM` trong Console Session đang hoạt động và tự hồi sinh sau ~1.5 giây nếu bị Task Manager kill.
     - **Điều khiển cả Màn hình khóa (`Winlogon` / `Win+L`) và hộp thoại UAC.**
     - **Block Remote Input (Khóa chuột/phím vật lý máy kia):** Chặn chuột/phím vật lý tại máy bị điều khiển nhưng vẫn cho phép chuột/phím điều khiển từ xa đi qua.
     - **Blank Remote Screen (Làm tối màn hình máy kia):** Phủ đen toàn bộ màn hình vật lý của máy bị điều khiển nhưng người điều khiển từ xa vẫn nhìn thấy và click/gõ lên desktop bình thường.
  5. **Audit Log 2 chiều:** Ghi nhận đầy đủ lịch sử kết nối đến (`[HOST]`), đi điều khiển máy khác (`[CTRL]`), và sự kiện Service (`[SVC]`) vào cả giao diện lẫn file log theo ngày trên ổ cứng.
  6. **Auto-Update qua GitHub Releases:** Tự động kiểm tra bản mới khi mở app và có nút **Kiểm tra Update** để tải & tự cập nhật từ GitHub.
  7. **Nhận diện thương hiệu:** Bộ logo & icon riêng thiết kế dựa trên logo gốc **NKI** của người dùng.

---

## 2. Thông Tin Môi Trường, Đường Dẫn & Thiết Bị Thực Tế

- **Thư mục dự án (Workspace):** `f:\Project\UltraChill`
- **GitHub Repository:** `https://github.com/PrimiasArt/UltraChill` (nhánh chính: `main`)
- **Phiên bản hiện tại:** `v1.0.7` (quản lý tập trung tại `f:\Project\UltraChill\Directory.Build.props`)
- **Đường dẫn `.NET 8 SDK` trên máy dev:**
  - Runtime `.NET 8.0.34` có tại `C:\Program Files\dotnet\dotnet.exe` (không có SDK ở đó).
  - **SDK `.NET 8.0.428` được cài tại:** `C:\Users\Admin\AppData\Local\Microsoft\dotnet\dotnet.exe` (`$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe`). **Lưu ý:** Khi chạy lệnh `dotnet build/test/publish` trong PowerShell mới, luôn gọi qua `"$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"`.
- **Công cụ khác có sẵn trên máy:**
  - `git` (`D:\Program Files\Git\cmd\git.exe` — đã đăng nhập sẵn quyền push lên `PrimiasArt/UltraChill`, không có `gh` CLI).
  - `python` (`C:\Program Files\Python311\python.exe`, có sẵn thư viện `Pillow` / `PIL`).
  - `node` (`C:\Program Files\nodejs\node.exe`).
- **Tài nguyên Logo gốc của user:**
  - Logo gốc NKI: `F:\Elements\Logo NKI\256x256.png` (và mẫu tham chiếu `F:\Elements\Logo NKI\Chill PolyBuilder\256x256.png`).
  - Bộ icon UltraChill đã xuất đầy đủ kích thước (`16`, `32`, `64`, `124`, `256`, `512` PNG + ICO + `app_icon.ico`) tại: `F:\Elements\Logo NKI\UltraChill\` và nhúng trong `src\UltraChill.App\Assets\`.
- **Dữ liệu runtime trên Windows:**
  - Cấu hình: `C:\ProgramData\UltraChill\config.json`
  - Khóa định danh máy: `C:\ProgramData\UltraChill\identity.json` (mã hóa DPAPI `DataProtectionScope.LocalMachine`)
  - File Audit Log hàng ngày: `C:\ProgramData\UltraChill\logs\audit-YYYY-MM-DD.log`
  - Thư mục nhận file gửi từ xa: `%USERPROFILE%\Downloads\UltraChill\`
- **Hai máy thực tế user đang sử dụng để kiểm thử:**
  1. **Máy điều khiển / Máy Dev:** `DESKTOP-HU22KTG` (Fixed ID: `PC-HLC`, LAN: `192.168.1.20`, Tailscale: `100.123.191.12`).
  2. **Máy bị điều khiển (Laptop):** `HALOCOM-BALISA` (Fixed ID: `LAP-BEARAMISU`, LAN: `192.168.1.9`, Tailscale: `100.79.88.121`).

---

## 3. Cấu Trúc Solution & Giải Thích Chi Tiết Từng Module

Solution `UltraChill.sln` gồm 4 project (`net8.0-windows`):

```text
f:\Project\UltraChill\
├── Directory.Build.props                 # Quản lý Version hiện tại (1.0.7), Company, Product
├── UltraChill.sln
├── README.md
├── context.md                            # File ngữ cảnh này
├── docs\
│   └── Instruction.html                  # Tài liệu hướng dẫn chi tiết tự chứa ảnh chụp UI dạng Base64 + sơ đồ SVG Tailscale
├── scripts\
│   ├── install-service.ps1               # Script PowerShell Admin cài đặt UltraChillService + mở Firewall port 7890
│   └── uninstall-service.ps1             # Script gỡ UltraChillService & xóa Firewall rule
├── .github\workflows\
│   └── release.yml                       # GitHub Actions: tự động test, publish single-file win-x64 và tạo GitHub Release khi push tag v*
├── dist\
│   └── UltraChill-v1.0.7-win-x64\        # Bản build self-contained single-file mới nhất (+ file .zip cùng cấp)
├── src\
│   ├── UltraChill.Core\                  # Thư viện lõi (Bảo mật, Giao thức, Chụp màn hình, Điều khiển chuột/phím, Mạng, Auto-Update)
│   ├── UltraChill.Service\               # Windows Service Watchdog (Session 0) + Headless SYSTEM Session Agent (Session 1+)
│   └── UltraChill.App\                   # Ứng dụng giao diện WPF (Cho phép điều khiển + Viewer điều khiển máy khác)
└── tests\
    └── UltraChill.Tests\                 # Bộ kiểm thử tự động xUnit (7/7 tests pass)
```

### 3.1. `src/UltraChill.Core`
- **`Security/DeviceIdentity.cs`**:
  - Tạo/lưu khóa dài hạn `ECDsa` (curve `nistP256`).
  - Sinh `DeviceId` dạng `UC-XXXX-XXXX` (4 byte đầu SHA-256 của SubjectPublicKeyInfo) và `Fingerprint` (16 byte đầu SHA-256 dạng `AA:BB:...`).
  - Mã hóa khóa bí mật PKCS#8 bằng Windows DPAPI `DataProtectionScope.LocalMachine` (có cơ chế tự động migrate từ file `CurrentUser` cũ) để cả tiến trình UI `[Admin]` lẫn tiến trình Service `[SYSTEM]` đều đọc chung một `DeviceId`.
- **`Security/EncryptedChannel.cs`**:
  - Thực hiện bắt tay 2 chiều qua `Stream`: hai bên trao đổi `ProtocolVersion (1)`, `DeviceId`, `DeviceName`, `IdentityPublicKey` (ECDSA), `EphemeralPublicKey` (ECDH P-256), `Nonce` (32 byte ngẫu nhiên) và chữ ký ECDSA trên toàn bộ transcript.
  - Dẫn xuất 64 byte key material qua `HKDF.DeriveKey(SHA256, sharedSecret, salt: serverNonce||clientNonce, info: "UltraChill-E2EE-v1")` tách thành 2 khóa `AesGcm` độc lập cho chiều gửi và chiều nhận (`serverToClientKey` / `clientToServerKey`) cùng prefix nonce riêng (`0x53525631` vs `0x434C4E31`).
  - Mỗi gói tin mã hóa kèm AAD `[PacketType | uint64 counter]`, chống giả mạo, sửa đổi và phát lại.
- **`Security/PinProtector.cs`**:
  - Băm Master PIN và Fixed Access Password bằng `Rfc2898DeriveBytes.Pbkdf2` (SHA-256, 120.000 vòng, 16-byte salt), kiểm tra hằng thời gian bằng `CryptographicOperations.FixedTimeEquals`.
- **`Security/ConfigStore.cs`**:
  - Lưu/đọc `UltraChillConfig` (`ListenPort = 7890`, `CustomFixedId`, `FixedAccessPasswordHash`, `MasterPinHash`, `AutoBlockInputOnConnect`, `AutoBlankScreenOnConnect`, `JpegQuality = 70`, `TargetFps = 24`, `TrustedDevices`, `SavedPeers`).
- **`Security/AuditLogger.cs`**:
  - Ghi log đồng bộ an toàn luồng ra `C:\ProgramData\UltraChill\logs\audit-YYYY-MM-DD.log` (có fallback về `%LOCALAPPDATA%\UltraChill\logs` nếu thiếu quyền) và phát event `EntryLogged` lên giao diện thời gian thực.
- **`Security/HostAgentMutex.cs`**:
  - Quản lý Global Named Mutex `Global\UltraChill_HostAgent_Active` với `MutexSecurity` cấp quyền cho `WellKnownSidType.WorldSid` (`Everyone`). Chỉ tiến trình agent chạy ngầm mới giữ mutex này; giúp cả Service ở Session 0 và UI ở Session 1 biết chính xác agent nền có đang mở cổng `7890` hay không.
- **`Protocol/PacketTypes.cs`**:
  - Định nghĩa `PacketType`, `MouseAction`, `SpecialKeyType`, `RemoteControlCommand`, struct `MouseInputPayload` (tọa độ chuẩn hóa `0.0 .. 1.0`), `KeyInputPayload` (`VirtualKey`, `ScanCode`, `IsKeyUp`, `IsExtended`), và `FrameCodec`.
- **`Native/ScreenCapturer.cs` & `DesktopHelper`**:
  - Dùng trực tiếp Win32 GDI `GetSystemMetrics` + `GetDC(IntPtr.Zero)` + `CreateCompatibleDC` + `CreateCompatibleBitmap` + `BitBlt(..., SRCCOPY | CAPTUREBLT)` + `DrawIconEx` vẽ con trỏ chuột.
  - Băm SHA-256 ảnh JPEG để bỏ qua việc gửi lại khung hình tĩnh không đổi.
  - `DesktopHelper.SwitchToInputDesktop()` mở `OpenInputDesktop(0, false, DESKTOP_ALL_ACCESS = 0x01FF)` (bắt buộc có `DESKTOP_JOURNALPLAYBACK = 0x0020`), so sánh tên desktop (`UOI_NAME`), chỉ gọi `SetThreadDesktop` khi tên desktop thay đổi (`Default` ↔ `Winlogon`), và lưu `[ThreadStatic] _assignedDesktop` để không đóng nhầm handle đang sử dụng.
  - Nếu `SwitchToInputDesktop()` trả về `false` (khi máy Host chỉ chạy chế độ App `[Admin]` mà màn hình bị khóa sang `Winlogon`), tự động vẽ một khung hình thông báo hướng dẫn bật `Watchdog Service (SYSTEM)` thay vì để màn hình bị đơ.
- **`Native/InputInjector.cs`**:
  - Bơm chuột qua `SendInput` (`MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK | MOUSEEVENTF_MOVE` trên dải `0..65535`).
  - Bơm phím qua `SendInput` (tự động gọi `MapVirtualKey` điền `wScan` nếu `ScanCode == 0`).
  - Hỗ trợ `SendSAS(false)` (`sas.dll`) cho `Ctrl+Alt+Del` và `LockWorkStation()`.
  - Ghi log giới hạn tần suất (mỗi 10s) vào `AuditLogger` nếu `SendInput` trả về `0`.
- **`Native/InputBlocker.cs`**:
  - Tạo luồng riêng chạy Win32 message loop cài `WH_MOUSE_LL` và `WH_KEYBOARD_LL`. Chặn (`return 1`) mọi sự kiện chuột/phím vật lý (`(flags & LLMHF_INJECTED) == 0` / `(flags & LLKHF_INJECTED) == 0`) nhưng cho phép toàn bộ thao tác điều khiển từ xa đi qua mượt mà.
- **`Native/BlankScreenManager.cs`**:
  - Mở `CurtainForm` màu đen phủ toàn bộ `VirtualScreen` trên luồng STA riêng với `ExStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`, `SetLayeredWindowAttributes(..., 255, LWA_ALPHA)` và `SetWindowDisplayAffinity(..., WDA_EXCLUDEFROMCAPTURE = 0x11)`.
  - Đảm bảo 3 yếu tố cùng lúc: (1) Màn hình vật lý máy kia tối đen, (2) Người điều khiển từ xa vẫn nhìn thấy desktop thật bên dưới, (3) Click chuột và bàn phím xuyên thẳng qua màn hình đen xuống ứng dụng bên dưới mà không bị cướp focus.
- **`Networking/RemoteHostServer.cs`**:
  - Lắng nghe TCP trên `0.0.0.0:7890`, xác thực Whitelist hoặc Fixed Password / Master PIN.
  - Trong `RunSessionAsync`, khởi tạo **2 luồng OS thuần không cửa sổ**:
    - `UltraChill-Capture`: chụp hình liên tục theo `TargetFps`, đẩy vào `Channel<byte[]>(capacity: 1, DropOldest)` để task mạng gửi đi bất đồng bộ (tách biệt hoàn toàn tốc độ chụp GDI và băng thông mạng; tự phục hồi sau 200ms nếu gặp lỗi GDI lúc chuyển desktop).
    - `UltraChill-Input`: đọc lệnh chuột/phím từ `BlockingCollection<Action>(256)` và gọi `InputInjector`.
  - Tự động tắt `InputBlocker` và `BlankScreenManager` trong khối `finally` ngay khi phiên điều khiển ngắt kết nối để không bao giờ khóa kẹt máy từ xa nếu rớt mạng.
- **`Networking/RemoteClientSession.cs` & `NetworkHelper.cs`**:
  - Quản lý phiên kết nối chiều đi điều khiển, kiểm tra khớp Public Key đã lưu (`SavedPeers`), đo độ trễ RTT mỗi 2s, truyền clipboard và truyền file theo từng chunk 64 KB đã mã hóa.
  - `NetworkHelper` quét các card mạng đang Up, ưu tiên đưa địa chỉ VPN (`Tailscale`, `ZeroTier`, dải CGNAT `100.64.0.0/10`) lên đầu danh sách.
- **`Updates/GitHubUpdater.cs`**:
  - Gọi API `https://api.github.com/repos/PrimiasArt/UltraChill/releases/latest`, phân tích `tag_name` (`vX.Y.Z`), tải asset `.zip` (ưu tiên) hoặc `.exe`, giải nén vào `%TEMP%`, tạo `apply_update.bat` (dừng `UltraChillService`, tắt tiến trình cũ, `xcopy` đè bản mới, khởi động lại Service nếu có và mở lại `UltraChill.App.exe`).

### 3.2. `src/UltraChill.Service`
- **`Program.cs`**:
  - Nếu có cờ `--session-agent`: lấy `HostAgentMutex`, khởi tạo `RemoteHostServer` chạy trực tiếp trong tiến trình console không cửa sổ (không khởi tạo WPF) dưới quyền `SYSTEM`.
  - Nếu chạy bình thường: đăng ký Windows Service tên `UltraChillService` chạy `Worker`.
- **`Worker.cs` & `SessionLauncher.cs`**:
  - Ở Session 0 (`!Environment.UserInteractive`): vòng lặp 1.5s kiểm tra `WTSGetActiveConsoleSessionId()`. Nếu chưa có agent giữ `HostAgentMutex` (hoặc Console Session ID thay đổi do Fast User Switching / RDP), dùng `OpenProcessToken` -> `DuplicateTokenEx(..., SecurityImpersonation, TokenPrimary)` -> `SetTokenInformation(TokenSessionId)` -> `CreateProcessAsUser` để chạy `UltraChill.Service.exe --session-agent` ngay trong session đang hiển thị.

### 3.3. `src/UltraChill.App`
- **`App.xaml.cs`**:
  - Khi mở bình thường: kiểm tra `IsRunningAsAdministrator()`. Nếu chưa có quyền Admin, tự động gọi `Process.Start` với `Verb = "runas"` để xin quyền UAC rồi đóng bản thường (khắc phục giới hạn single-file `.NET` không đọc `RT_MANIFEST`).
- **`MainWindow.xaml` & `MainWindow.xaml.cs`**:
  - Hiển thị `UltraChill v1.0.7 [Admin]`, trạng thái `Watchdog Service`, nút **Kiểm tra Update**.
  - Cột trái (Host): Device ID (+ Fixed ID), nút `Copy Key`, Fingerprint, danh sách IP `[VPN]`/`[LAN]`, 2 checkbox `AutoBlockInput` / `AutoBlankScreen`, các nút: `Khởi động/Dừng Host`, `Bật/Tắt Watchdog Service (SYSTEM)`, `Gán ID & Pass cố định`, `Đặt / Đổi Master PIN`, `Thiết bị tin cậy (Whitelist)`, `Mở Audit Log`.
  - Cột phải (Controller): Nhập IP đích + Port `7890`, nút `Kết nối điều khiển (E2EE)`, danh sách `Máy đã lưu gần đây`.
  - Khung dưới: Console hiển thị trực tiếp `AuditLogger`.
- **`ViewerWindow.xaml` & `ViewerWindow.xaml.cs`**:
  - Toolbar điều khiển phiên từ xa: trạng thái E2EE, RTT ms, nút toggle `Khóa chuột/phím kia`, toggle `Làm tối màn hình kia`, `Ctrl+Alt+Del`, `Gửi Clipboard`, `Gửi File`, `ComboBox` chất lượng ảnh (`85%`, `65%`, `40%`), `Ngắt kết nối`.
  - Viewport ánh xạ chính xác tọa độ chuột theo kích thước thực của ảnh `Stretch="Uniform"`, giới hạn gửi `MouseMove` ở ngưỡng 16ms (~60 Hz), bắt toàn bộ phím qua `PreviewKeyDown`/`PreviewKeyUp`.

---

## 4. Lịch Sử Phiên Bản & Các Bẫy Kỹ Thuật Quan Trọng (KHÔNG ĐƯỢC TÁI PHẠM!)

| Bản | Thay đổi chính & Bài học kỹ thuật cốt lõi |
| :--- | :--- |
| `v1.0.0` | Bản đầu tiên: E2EE protocol, WPF UI, ScreenCapturer, InputInjector, InputBlocker, BlankScreen, Auto-Update GitHub. |
| `v1.0.1` | Thêm `AuditLogger` ghi file 2 chiều (`[HOST]`/`[CTRL]`), hộp thoại `FixedCredentialsDialog` gán cứng ID & Pass, tài liệu `docs/Instruction.html`. |
| `v1.0.2` | Thiết kế và nhúng bộ logo/icon UltraChill dựa theo logo gốc **NKI**. |
| `v1.0.3` | **Bẫy 1 (`BlankScreen` chặn click):** Cửa sổ đen `TopMost` nếu không có `WS_EX_TRANSPARENT \| WS_EX_LAYERED \| WS_EX_NOACTIVATE` sẽ hứng hết click chuột và cướp focus bàn phím. Đã sửa thành cửa sổ xuyên thấu hoàn toàn + thêm `MapVirtualKey` cho `ScanCode`. |
| `v1.0.4` | **Bẫy 2 (`PublishSingleFile` bỏ qua `app.manifest`):** Khi publish single-file trong .NET 8, `apphost` không tự nhúng `RT_MANIFEST` (`requireAdministrator`), khiến EXE chạy quyền User thường và bị Windows UIPI chặn `SendInput` (`error 5`). Đã sửa bằng tự nâng quyền `Verb = "runas"` trong `App.xaml.cs` + thêm nút 1-click cài Service trên UI. |
| `v1.0.5` | **Bẫy 3 (`OpenInputDesktop` thiếu `DESKTOP_JOURNALPLAYBACK`):** Kernel `win32kfull!xxxSendInput` bắt buộc desktop handle của luồng gọi `SendInput` phải có cờ `DESKTOP_JOURNALPLAYBACK (0x0020)`. Nếu gọi `OpenInputDesktop` thiếu cờ `0x0020` rồi `SetThreadDesktop`, ngay cả `[Admin]` và `[SYSTEM]` cũng bị lỗi `SendInput error 5 (Access Denied)`! Đã sửa bằng `DESKTOP_ALL_ACCESS (0x01FF)` và chỉ gọi `SetThreadDesktop` khi tên desktop thay đổi. |
| `v1.0.6` | **Bẫy 4 (Xung đột nhận diện tiến trình & DPAPI scope):** (a) Service không được kiểm tra `Process.GetProcessesByName("UltraChill.App")` vì sẽ nhận nhầm cửa sổ UI đang mở là agent nền -> phải dùng `HostAgentMutex` (`Global\UltraChill_HostAgent_Active`). (b) `identity.json` phải mã hóa DPAPI với `DataProtectionScope.LocalMachine` (không dùng `CurrentUser`) để `SYSTEM` Service giải mã được khóa do `Admin` tạo. (c) `DuplicateTokenEx` trong `SessionLauncher` phải dùng `SecurityImpersonation` (không dùng `SecurityIdentification`). |
| `v1.0.7` | **Bẫy 5 (Đứng hình ở Lock Screen `Winlogon`):** (a) Không bao giờ `break` thoát vòng lặp chụp hình khi gặp ngoại lệ GDI lúc Windows chuyển giữa `Default` ↔ `Winlogon`. (b) `SetThreadDesktop` sẽ thất bại (`ERROR_BUSY = 170`) nếu gọi trên luồng `.NET ThreadPool` đã từng dính cửa sổ ẩn của WPF/WinForms, và không được `CloseDesktop` ngay trên handle vừa gán cho luồng -> phải chạy Capture và Input trên **2 luồng OS riêng biệt không cửa sổ** và chạy agent nền qua `UltraChill.Service.exe --session-agent` (thuần console/worker dưới quyền `SYSTEM`, không khởi tạo WPF). |

---

## 5. Quy Trình Build, Test, Đóng Gói & Phát Hành Bản Mới

Khi thực hiện thay đổi mới (ví dụ nâng lên `v1.0.8`):

1. **Cập nhật số phiên bản** tại `f:\Project\UltraChill\Directory.Build.props` (`Version`, `AssemblyVersion`, `FileVersion`, `InformationalVersion`).
2. **Chạy kiểm thử tự động (bắt buộc pass hết 100%):**
   ```powershell
   $dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
   & $dotnet test f:\Project\UltraChill\UltraChill.sln --verbosity normal
   ```
3. **Đóng gói bản `win-x64` self-contained single-file vào `dist/`:**
   ```powershell
   $v = "1.0.8" # Thay bằng version mới
   $dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
   $distDir = "f:\Project\UltraChill\dist\UltraChill-v$v-win-x64"
   if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
   New-Item -ItemType Directory -Path $distDir -Force | Out-Null

   & $dotnet publish src/UltraChill.App/UltraChill.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $distDir
   & $dotnet publish src/UltraChill.Service/UltraChill.Service.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $distDir
   Copy-Item "scripts\*.ps1" $distDir
   Copy-Item "docs\Instruction.html" $distDir

   $zipPath = "f:\Project\UltraChill\dist\UltraChill-v$v-win-x64.zip"
   if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
   Compress-Archive -Path "$distDir\*" -DestinationPath $zipPath
   ```
4. **Commit, gắn Tag và Push lên GitHub (tự động kích hoạt GitHub Actions tạo Release cho Auto-Update):**
   ```powershell
   git add .
   git commit -m "feat(v$v): <mô tả thay đổi>"
   git tag "v$v"
   git push -u origin main --tags
   ```

---

## 6. Trạng Thái Hiện Tại & Các Hướng Phát Triển Tiếp Theo

### Trạng thái hiện tại (`v1.0.7`)
- Working tree sạch (`git status` clean), đồng bộ 100% với `origin/main` và tag `v1.0.7` trên GitHub.
- Bộ test `UltraChill.Tests`: **7/7 pass**, **0 Warning, 0 Error**.
- Điều khiển chuột/phím, `BlankScreen` xuyên click, `BlockInput`, gán ID/Pass cố định, Audit Log 2 chiều, Auto-Update và cơ chế `SYSTEM --session-agent` cho Lock Screen (`Winlogon`) đã hoàn thiện trong `v1.0.7`.

### Các tính năng tiềm năng nếu người dùng muốn nâng cấp thêm ở hội thoại mới
1. **Xác nhận/Tinh chỉnh thực tế trên Lock Screen (`v1.0.7`):** Kiểm tra phản hồi thực tế của user sau khi cài lại Watchdog Service bản `v1.0.7` trên `LAP-BEARAMISU` và thử nhấn `Win+L` mở khóa từ xa (ví dụ kiểm tra thêm nút gửi tổ hợp `Ctrl+Alt+Del` qua `SendSAS` nếu Windows yêu cầu SAS trước khi nhập PIN).
2. **Thu nhỏ xuống khay hệ thống (System Tray / NotifyIcon):** Cho phép bấm dấu `X` thu nhỏ `MainWindow` xuống khay đồng hồ thay vì thoát hẳn, muốn thoát thật từ menu chuột phải ở Tray vẫn bắt nhập Master PIN.
3. **Tối ưu hiệu năng hình ảnh (DXGI Desktop Duplication / Dirty Rectangles / Chọn từng màn hình):** Thay GDI `BitBlt` bằng DXGI Desktop Duplication (kèm fallback GDI cho `Winlogon`) hoặc chỉ truyền vùng ảnh thay đổi (tile diffing) để đạt 60 FPS siêu mượt qua mạng 4G/Tailscale, thêm menu chuyển đổi màn hình 1 / màn hình 2 nếu máy đích dùng đa màn hình.
4. **Kéo-thả File (Drag & Drop) & Đồng bộ Clipboard 2 chiều tự động** ngay trên `ViewerWindow` kèm thanh tiến trình % truyền file.
5. ** Khung Chat nhanh / Truyền âm thanh** giữa 2 máy giống UltraViewer nếu cần hỗ trợ từ xa.
