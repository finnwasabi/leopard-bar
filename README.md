<div align="center">

<img src="docs/images/banner.jpg" alt="Leopard Bar">

### Your bar display, alive.

Live stats, music and a machine leopard on watch, on the Jungle Leopard 9.16" USB display.<br>
One small Windows app. Free, open source, no account.

[![CI](https://github.com/finnwasabi/leopard-bar/actions/workflows/ci.yml/badge.svg)](https://github.com/finnwasabi/leopard-bar/actions/workflows/ci.yml)
[![License: GPL-3.0-or-later](docs/images/badge-license.svg)](LICENSE)
[![Windows 10 2004+ and 11](docs/images/badge-windows.svg)](#install)

[![Download for Windows](docs/images/download.svg)](https://github.com/finnwasabi/leopard-bar/releases/latest)

[Discussions](https://github.com/finnwasabi/leopard-bar/discussions) &nbsp;|&nbsp; [Report a problem](https://github.com/finnwasabi/leopard-bar/issues/new/choose) &nbsp;|&nbsp; [**Tiếng Việt bên dưới**](#tieng-viet)

<img src="docs/images/showcase.webp" alt="The six built-in themes on the panel, with moving values: Eyeshine, Prowl, Sentinel, Purr, Rosette and Blackout">

<sub>The six themes that come with it, drawn by the app itself. In Eyeshine, the rings around the eyes are your CPU and GPU.</sub>

</div>

> Leopard Bar is a personal project. It is **not affiliated with, sponsored or endorsed by Jungle Leopard or HONGTAI**. Product names and trademarks belong to their owners.

## Why you may like it

- **It looks like something you chose.** Six themes in black and white, made for this 1920×462 strip, and an editor for your own.
- **It works by itself.** Load, clocks, power, memory, disk, network, GPU and drive temperature are read without any other program and without a kernel driver.
- **You forget that it runs.** A still theme takes 0.03 to 0.05% of the CPU on the PC it was built on.
- **It does not nag.** No account, no telemetry. Updates are signed, wait for your game to end, and install only when you click.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/panel-dark.jpg">
  <img src="docs/images/panel-light.jpg" alt="The Panel page: what the display shows, brightness, pause and connection">
</picture>

## What it does

| | |
|---|---|
| **Now playing** | Title, artist, cover and progress from any app, YouTube in Chrome included. The panel can switch to a music theme while something plays. |
| **Theme editor** | Drag, snap, group, undo. The preview is pixel for pixel what the panel gets. |
| **Vendor themes** | Opens `.ht` files and browses the vendor's free collection. Video backgrounds are decoded on the GPU. |
| **Wireless batteries** | Mouse, keyboard, headset, controllers. A sleeping device keeps its last level. |
| **Rests with your displays** | When Windows turns your screens off, the panel goes dark too, and comes back with them. Dims at night on a schedule, plus off and pause. |
| **Reconnects** | After unplugging, sleep and restarts, without a click. |
| **Second screen** | A column with time, weather and the output of your own command on another small screen. [How it works](docs/SIDE-COLUMN.md) |

| Themes | Editor |
|---|---|
| ![Themes page](docs/images/themes-dark.jpg) | ![Editor](docs/images/editor-dark.jpg) |

## Do I need AIDA64?

No. One group of values is the exception: Windows keeps the **CPU temperature, case fans and pump** behind a kernel driver, and Leopard Bar deliberately ships none, so that it cannot get in the way of an anti-cheat or of memory integrity.

| Value | Leopard Bar alone | With AIDA64, HWiNFO or LibreHardwareMonitor |
|---|:---:|:---:|
| CPU load, clock, power | Yes ¹ | Yes |
| GPU load, clock, memory, temperature, fan, power | Yes ² | Yes |
| Memory, disk, drive temperature, network | Yes | Yes |
| CPU temperature | No ³ | Yes |
| CPU voltage, case fans, pump | No | Yes |

If one of the three runs, it is picked up by itself. HWiNFO and LibreHardwareMonitor are free for personal use (the free HWiNFO stops sharing after 12 hours). Their support was written from documentation and sample data so far, so [tell me how it goes](https://github.com/finnwasabi/leopard-bar/discussions).

<sub>¹ Power needs Windows 11 and a processor that reports it. ² Power needs an AMD or NVIDIA driver; tested on an RX 7800 XT, not yet on NVIDIA. ³ Some AMD processors with Radeon graphics may report it; untested.</sub>

## How light

Ryzen 7 5700X3D, RX 7800 XT, Windows 11, real panel. CPU is the share of the whole machine, as in Task Manager. Your PC will give other numbers.

| On the panel | Frames | CPU | Private memory |
|---|---:|---:|---:|
| Still theme with a clock | about 1 per second | **0.03 to 0.05%** | 49 to 52 MB |
| Theme with a video background | 30 per second | **1.04 to 1.59%** | 151 to 161 MB |

[Method and more numbers](docs/MEASUREMENTS.md)

## Install

1. Quit Jungle Leopard Display from its tray icon and turn off its start with Windows. Two programs cannot share the panel.
2. Get **LeopardBar-Setup** from the [latest release](https://github.com/finnwasabi/leopard-bar/releases/latest) and open it. No administrator rights, no .NET.
3. The panel lights up within seconds. Click the leopard next to the clock to open the window.

> [!NOTE]
> The installer has no code signing certificate, so Windows may say "Windows protected your PC". Choose **More info**, then **Run anyway**. You can [check the download](SECURITY.md#check-a-download) first.

| Display | USB id | State |
|---|---|---|
| Jungle Leopard 9.16" (HONGTAI `MONITOR`), firmware 3.2 | `33C3:7792` | In daily use |
| Same family | `33C3:7788` | Recognised, untested |

**Safe for the panel.** Leopard Bar only sends the commands for information, brightness, live mode, pictures and clearing. Commands that write to the panel's storage, restart it or flash firmware are not in the code.

## Contribute

Bug reports, ideas, themes and pull requests are welcome, in English or Vietnamese. Start with [CONTRIBUTING.md](CONTRIBUTING.md). [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) explains how the parts fit together, [docs/HT-FORMAT.md](docs/HT-FORMAT.md) the theme format of the vendor, and [design/README.md](design/README.md) how the pictures were made.

## Thanks

To [BatteryHub](https://github.com/krisgfx9/Wireless-Device-Battery-Monitor) for the code behind the battery levels, and to [leopard-jungle-display-macos](https://github.com/daitran111092/leopard-jungle-display-macos), [jungle-leopard](https://github.com/nickadam/jungle-leopard), [hongtai-panel](https://github.com/kechie/hongtai-panel) and [pc-screens](https://github.com/hieubui2409/pc-screens) for their notes on the panel. All notices are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Licence

[GPL-3.0 or later](LICENSE). You may use, change and share it. Whoever shares a changed version shares its source code too. Vendor themes are the vendor's work; the app downloads them to your PC when you ask and does not redistribute them.

---

<a id="tieng-viet"></a>

<div align="center">

# Tiếng Việt

### Màn hình thanh của bạn, có hồn.

Thông số máy, nhạc đang phát và một con báo máy đứng canh, trên màn USB Jungle Leopard 9.16".<br>
Một app Windows nhỏ gọn. Miễn phí, mã nguồn mở, không cần tài khoản.

[![Tải về cho Windows](docs/images/download-vi.svg)](https://github.com/finnwasabi/leopard-bar/releases/latest)

[Hỏi đáp](https://github.com/finnwasabi/leopard-bar/discussions) &nbsp;|&nbsp; [Báo lỗi](https://github.com/finnwasabi/leopard-bar/issues/new/choose) &nbsp;|&nbsp; [English](#why-you-may-like-it)

</div>

> Leopard Bar là dự án cá nhân, **không liên quan tới Jungle Leopard hay HONGTAI** và không được họ tài trợ hay xác nhận. Tên sản phẩm và nhãn hiệu thuộc về chủ sở hữu tương ứng.

## Vì sao đáng thử

- **Đẹp theo ý bạn.** Sáu theme đen trắng làm riêng cho dải màn 1920×462, kèm trình thiết kế để tự làm.
- **Tự chạy được một mình.** Tải, xung, công suất, RAM, ổ đĩa, mạng, nhiệt độ GPU và SSD đều đọc được mà không cần phần mềm nào khác, không cần driver kernel.
- **Chạy mà như không.** Theme tĩnh tốn 0,03 đến 0,05% CPU trên chiếc PC đã làm ra nó.
- **Không làm phiền.** Không tài khoản, không thu thập dữ liệu. Bản cập nhật có chữ ký, đợi bạn chơi game xong, và chỉ cài khi bạn bấm.

## Có gì trong đó

| | |
|---|---|
| **Nhạc đang phát** | Tên bài, ca sĩ, ảnh bìa, thanh thời gian từ mọi app, kể cả YouTube trong Chrome. Có thể tự đổi sang theme nhạc khi có bài đang phát. |
| **Trình thiết kế theme** | Kéo thả, bắt dính, nhóm lớp, hoàn tác. Ảnh xem trước giống từng điểm ảnh với thứ hiện trên màn. |
| **Theme của hãng** | Mở file `.ht` và duyệt bộ sưu tập miễn phí của hãng. Nền video giải mã bằng GPU. |
| **Pin thiết bị không dây** | Chuột, bàn phím, tai nghe, tay cầm. Thiết bị ngủ thì giữ mức pin cuối. |
| **Nghỉ cùng màn hình** | Windows tắt màn hình thì màn Leopard cũng tối theo, và sáng lại cùng lúc. Có giảm sáng ban đêm theo giờ, tắt màn và tạm dừng. |
| **Tự nối lại** | Sau khi rút cắm, ngủ dậy hay khởi động lại, không cần bấm gì. |
| **Màn hình phụ** | Một cột giờ, thời tiết và kết quả từ lệnh của riêng bạn trên một màn nhỏ khác. [Cách dùng](docs/SIDE-COLUMN.md) |

## Có cần AIDA64 không?

Không. Chỉ có một nhóm ngoại lệ: Windows giấu **nhiệt độ CPU, quạt thùng máy và bơm tản nước** sau driver kernel. Leopard Bar cố ý không kèm driver nào, để không đụng chạm phần mềm chống gian lận trong game hay tính năng memory integrity.

| Thông số | Chỉ Leopard Bar | Có AIDA64, HWiNFO hoặc LibreHardwareMonitor |
|---|:---:|:---:|
| CPU: tải, xung, công suất | Có ¹ | Có |
| GPU: tải, xung, bộ nhớ, nhiệt độ, quạt, công suất | Có ² | Có |
| RAM, ổ đĩa, nhiệt độ ổ, mạng | Có | Có |
| Nhiệt độ CPU | Không ³ | Có |
| Điện áp CPU, quạt thùng máy, bơm | Không | Có |

Phần mềm nào trong ba cái đang chạy thì app tự nhận. HWiNFO và LibreHardwareMonitor miễn phí cho cá nhân (HWiNFO bản miễn phí ngừng chia sẻ số liệu sau 12 giờ). Phần hỗ trợ hai cái này mới viết theo tài liệu và dữ liệu mẫu, bạn dùng thử thì [cho tôi biết kết quả](https://github.com/finnwasabi/leopard-bar/discussions).

<sub>¹ Công suất cần Windows 11 và CPU có báo số này. ² Công suất cần driver AMD hoặc NVIDIA; đã thử trên RX 7800 XT, chưa thử trên NVIDIA. ³ Một số CPU AMD có nhân đồ hoạ Radeon có thể báo; chưa thử.</sub>

## Nhẹ cỡ nào

Ryzen 7 5700X3D, RX 7800 XT, Windows 11, màn thật. Phần trăm là của cả máy, như Task Manager. Máy khác sẽ ra số khác.

| Trên màn | Khung hình | CPU | Bộ nhớ riêng |
|---|---:|---:|---:|
| Theme tĩnh có đồng hồ | khoảng 1 mỗi giây | **0,03 đến 0,05%** | 49 đến 52 MB |
| Theme nền video | 30 mỗi giây | **1,04 đến 1,59%** | 151 đến 161 MB |

## Cài đặt

1. Thoát Jungle Leopard Display từ khay hệ thống và tắt mục khởi động cùng Windows của nó. Hai chương trình không dùng chung màn được.
2. Tải **LeopardBar-Setup** ở [bản mới nhất](https://github.com/finnwasabi/leopard-bar/releases/latest) rồi mở. Không cần quyền quản trị, không cần .NET.
3. Màn sáng lên trong vài giây. Bấm biểu tượng con báo cạnh đồng hồ để mở cửa sổ.

Bộ cài chưa có chứng chỉ ký mã nên Windows có thể hiện "Windows protected your PC". Bấm **More info** rồi **Run anyway**. Muốn chắc thì [kiểm tra file tải về](SECURITY.md#check-a-download) trước.

**An toàn cho màn.** App chỉ gửi lệnh hỏi thông tin, độ sáng, chế độ trực tiếp, hình ảnh và xoá màn. Lệnh ghi vào bộ nhớ màn, khởi động lại hay nạp firmware không có trong mã nguồn.

## Đóng góp

Báo lỗi, ý tưởng, theme và pull request đều được chào đón, viết tiếng Việt hay tiếng Anh đều được. Bắt đầu ở [CONTRIBUTING.md](CONTRIBUTING.md), còn [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) giải thích các phần ghép với nhau ra sao.
