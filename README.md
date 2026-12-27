<div align="center">

<img src="docs/images/banner.jpg" alt="Leopard Bar">

**Màn hình thanh 9.16 inch của bạn, đẹp hơn và nhẹ hơn hẳn phần mềm đi kèm.**

[![CI](https://github.com/finnwasabi/leopard-bar/actions/workflows/ci.yml/badge.svg)](https://github.com/finnwasabi/leopard-bar/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/finnwasabi/leopard-bar?color=F5A524)](https://github.com/finnwasabi/leopard-bar/releases/latest)
[![License](https://img.shields.io/badge/license-GPL--3.0--or--later-24120A)](LICENSE)
![Windows 10 2004+](https://img.shields.io/badge/Windows-10%202004%2B%20%7C%2011-24120A)

[**Tải bản mới nhất**](https://github.com/finnwasabi/leopard-bar/releases/latest) &nbsp;|&nbsp; [Hỏi đáp](https://github.com/finnwasabi/leopard-bar/discussions) &nbsp;|&nbsp; [Báo lỗi](https://github.com/finnwasabi/leopard-bar/issues/new/choose) &nbsp;|&nbsp; [**English below**](#english)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/panel-dark.jpg">
  <img src="docs/images/panel-light.jpg" alt="Trang Panel của Leopard Bar với theme Eyeshine">
</picture>

</div>

Leopard Bar điều khiển màn hình USB **Jungle Leopard 9.16"** (1920×462, USB `33C3:7792`), loại màn dài đặt dưới màn hình chính hoặc trong thùng máy. Nó thay hẳn phần mềm của hãng: một chương trình nhỏ tự vẽ từng khung hình, không cần tài khoản, không quảng cáo, không gửi dữ liệu đi đâu.

> Đây là dự án cá nhân, **không liên quan tới Jungle Leopard hay HONGTAI** và không được họ tài trợ hay xác nhận. Tên sản phẩm và nhãn hiệu thuộc về chủ sở hữu tương ứng.

## Theme có sẵn

| | |
|---|---|
| ![Eyeshine](assets/themes/eyeshine/preview.jpg)<br>**Eyeshine**: hai mắt báo là đồng hồ CPU và GPU | ![Prowl](assets/themes/prowl/preview.jpg)<br>**Prowl**: tám ô số liệu trong đêm mưa |
| ![Savanna](assets/themes/savanna/preview.jpg)<br>**Savanna**: đồng hồ trên mặt trời lặn | ![Rosette](assets/themes/rosette/preview.jpg)<br>**Rosette**: khung lông báo |
| ![Blackout](assets/themes/blackout/preview.jpg)<br>**Blackout**: giờ thật to, đọc được từ xa | ![Purr](assets/themes/purr/preview.jpg)<br>**Purr**: bài hát đang phát |

Chưa ưng thì sửa bằng trình thiết kế, mở theme `.ht` bạn đang có, hoặc lấy từ bộ sưu tập miễn phí của hãng ngay trong app.

## Có gì trong đó

- **Số liệu máy không cần cài gì thêm.** CPU, GPU, RAM, ổ đĩa, mạng, nhiệt độ và quạt GPU đọc thẳng từ Windows. Muốn có nhiệt độ CPU, công suất và điện áp thì mở thêm AIDA64, HWiNFO hoặc LibreHardwareMonitor.
- **Nhạc đang phát** từ mọi ứng dụng, kể cả YouTube trong Chrome, có ảnh bìa và thanh thời gian.
- **Pin thiết bị không dây**: chuột, bàn phím, tai nghe, tay cầm. Thiết bị ngủ thì giữ mức pin cuối cùng.
- **Trình thiết kế theme** kéo thả, có hoàn tác, bắt dính, nhóm lớp. Ảnh xem trước giống hệt thứ hiện trên màn.
- **Nền video** giải mã bằng GPU.
- **Tự giảm sáng ban đêm**, tắt màn, tạm dừng. Rút cắm lại hay ngủ dậy thì tự nối lại.
- **Cột trên màn hình phụ**: giờ, thời tiết và kết quả từ lệnh của riêng bạn. [Cách dùng](docs/SIDE-COLUMN.md).
- **Tự cập nhật**: bản mới được tải ngầm, kiểm chữ ký, và chỉ cài khi bạn bấm.

| Theme | Trình thiết kế |
|---|---|
| ![Trang theme](docs/images/themes-dark.jpg) | ![Trình thiết kế](docs/images/editor-dark.jpg) |

## Nhẹ cỡ nào

Đo trên một PC (Ryzen 7 5700X3D, RX 7800 XT, Windows 11) với màn hình thật. Phần trăm là của cả máy, như Task Manager hiện. Máy khác sẽ ra số khác.

| Trên màn | Khung hình | CPU | Bộ nhớ riêng |
|---|---:|---:|---:|
| Theme tĩnh có đồng hồ | khoảng 1 mỗi giây | **0,03 đến 0,05%** | 49 đến 52 MB |
| Theme nền video | 30 mỗi giây | **1,04 đến 1,59%** | 151 đến 161 MB |

Cách đo và các số khác: [docs/MEASUREMENTS.md](docs/MEASUREMENTS.md).

## Cài đặt

1. Thoát phần mềm Jungle Leopard Display từ khay hệ thống và tắt mục khởi động cùng Windows của nó. Hai chương trình không dùng chung màn được.
2. Tải **LeopardBar-Setup** ở [trang phát hành](https://github.com/finnwasabi/leopard-bar/releases/latest) rồi mở. Không cần quyền quản trị, không cần cài .NET.
3. Màn sáng lên trong vài giây. Bấm biểu tượng con báo ở khay để mở cửa sổ.

Bộ cài chưa có chứng chỉ ký mã nên Windows có thể hiện "Windows protected your PC". Bấm **More info** rồi **Run anyway**. Muốn chắc thì [kiểm tra file tải về](SECURITY.md#check-a-download).

| Màn hình | USB | Tình trạng |
|---|---|---|
| Jungle Leopard 9.16" (HONGTAI `MONITOR`), firmware 3.2 | `33C3:7792` | Dùng hằng ngày |
| Cùng họ | `33C3:7788` | Có nhận, chưa thử |

HWiNFO và LibreHardwareMonitor được viết theo tài liệu của chúng và mới chạy qua dữ liệu mẫu. Nếu bạn dùng thử, [cho tôi biết kết quả](https://github.com/finnwasabi/leopard-bar/discussions).

## An toàn cho màn hình

Leopard Bar chỉ gửi các lệnh hỏi thông tin, độ sáng, chế độ trực tiếp, khung hình và xoá màn. Lệnh ghi vào bộ nhớ của màn, khởi động lại hay nạp firmware không có trong mã nguồn. Không có driver riêng.

---

<a id="english"></a>

## English

**Your 9.16 inch bar display, better looking and far lighter than with the software it came with.**

Leopard Bar drives the **Jungle Leopard 9.16"** USB display (1920×462, USB `33C3:7792`), the long screen that sits under a monitor or inside a case. It replaces the vendor's software: one small program draws every frame itself. No account, no ads, and nothing about you is sent anywhere.

> This is a personal project, **not affiliated with Jungle Leopard or HONGTAI**, nor sponsored or endorsed by them. Product names and trademarks belong to their owners.

### What it does

- **Six built-in themes**, shown above. Eyeshine makes the leopard's eyes the gauges for CPU and GPU.
- **Readings without installing anything else.** CPU, GPU, memory, disk, network, GPU temperature and fan come from Windows. For CPU temperature, power and voltages, run AIDA64, HWiNFO or LibreHardwareMonitor beside it.
- **Now playing** from any app, YouTube in Chrome included, with artwork and progress.
- **Batteries of wireless devices**: mice, keyboards, headsets, controllers. A sleeping device keeps its last level.
- **A theme editor** with drag and drop, undo, snapping and groups. Its preview is exactly what the panel gets.
- **Your themes come along.** Open vendor `.ht` files or browse the vendor's free collection in the app. Video backgrounds are decoded on the GPU.
- **Dimming at night**, off, pause. It reconnects by itself after unplugging and sleep.
- **A column on a second screen** with time, weather and the output of your own command. [How it works](docs/SIDE-COLUMN.md).
- **Signed updates**: downloaded in the background, installed only when you click.

### How light

Measured on one PC (Ryzen 7 5700X3D, RX 7800 XT, Windows 11) with a real panel. CPU is the share of the whole machine.

| On the panel | Frames | CPU | Private memory |
|---|---:|---:|---:|
| Still theme with a clock | about 1 per second | **0.03 to 0.05%** | 49 to 52 MB |
| Theme with a video background | 30 per second | **1.04 to 1.59%** | 151 to 161 MB |

Method and more numbers: [docs/MEASUREMENTS.md](docs/MEASUREMENTS.md).

### Install

1. Quit Jungle Leopard Display from its tray icon and turn off its start with Windows. The two cannot share the panel.
2. Get **LeopardBar-Setup** from the [releases page](https://github.com/finnwasabi/leopard-bar/releases/latest) and open it. It needs no administrator rights and no .NET.
3. The panel lights up within seconds. Click the leopard in the tray to open the window.

The installer has no code signing certificate, so Windows may say "Windows protected your PC". Choose **More info**, then **Run anyway**. To be sure, [check the download](SECURITY.md#check-a-download).

Panel `33C3:7792` with firmware 3.2 is used daily. `33C3:7788` of the same family is recognised but untested. HWiNFO and LibreHardwareMonitor were written from their documentation and only tried with sample data so far; [tell me how it goes](https://github.com/finnwasabi/leopard-bar/discussions).

### Safe for the panel

Leopard Bar only sends the commands for information, brightness, live mode, pictures and clearing the screen. Commands that write to the panel's storage, restart it or flash firmware are not in the code. There is no driver.

### For developers

.NET 9, NativeAOT, Skia and Avalonia. [Architecture](docs/ARCHITECTURE.md), [the vendor theme format](docs/HT-FORMAT.md), [how the design was made](design/README.md), [contributing](CONTRIBUTING.md).

## Licence

[GPL-3.0 or later](LICENSE), because the battery part is built from [BatteryHub](https://github.com/krisgfx9/Wireless-Device-Battery-Monitor). Everything else that is included: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Vendor themes are the vendor's work; Leopard Bar downloads them to your PC when you ask and does not redistribute them.

Thanks to [leopard-jungle-display-macos](https://github.com/daitran111092/leopard-jungle-display-macos), [jungle-leopard](https://github.com/nickadam/jungle-leopard), [hongtai-panel](https://github.com/kechie/hongtai-panel) and [pc-screens](https://github.com/hieubui2409/pc-screens) for their notes on the panel.
