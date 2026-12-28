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

### Dải màn nhỏ, giờ mới đáng nhìn.

Thông số máy, bài đang nghe và một con báo máy ngồi canh, trên màn USB Jungle Leopard 9.16".<br>
Một app Windows nhỏ gọn. Miễn phí, mã nguồn mở, không bắt đăng nhập.

[![Tải về cho Windows](docs/images/download-vi.svg)](https://github.com/finnwasabi/leopard-bar/releases/latest)

[Hỏi đáp](https://github.com/finnwasabi/leopard-bar/discussions) &nbsp;|&nbsp; [Báo lỗi](https://github.com/finnwasabi/leopard-bar/issues/new/choose) &nbsp;|&nbsp; [English](#why-you-may-like-it)

</div>

> Đây là dự án cá nhân của mình, **không dính dáng gì tới Jungle Leopard hay HONGTAI**, cũng không được họ tài trợ hay bảo chứng. Tên sản phẩm và nhãn hiệu là của chủ sở hữu.

## Vì sao đáng thử

- **Nhìn đã mắt.** Sáu theme đen trắng vẽ riêng cho dải màn 1920×462. Chưa ưng thì mở trình thiết kế, tự làm một cái.
- **Cài xong là chạy.** Tải, xung, công suất, RAM, ổ đĩa, mạng, nhiệt độ card đồ hoạ và SSD: app tự đọc, không cần phần mềm nào khác, không đụng tới driver kernel.
- **Nhẹ tới mức quên luôn.** Theme tĩnh chỉ ăn 0,03 đến 0,05% CPU trên máy của mình.
- **Không làm phiền.** Không tài khoản, không theo dõi. Có bản mới thì đợi bạn chơi xong game mới báo, và bạn bấm mới cài. Bản nào cũng có chữ ký.

## Có gì trong đó

| | |
|---|---|
| **Nhạc đang nghe** | Hiện tên bài, ca sĩ, ảnh bìa và thời gian chạy từ mọi app, cả YouTube trong Chrome. Bật nhạc lên là màn tự chuyển sang theme nhạc, nếu bạn muốn. |
| **Tự làm theme** | Kéo, thả, căn lề, gom nhóm, lỡ tay thì hoàn tác. Trong app thấy sao, lên màn y vậy. |
| **Theme của hãng** | Mở được file `.ht` và tải thẳng từ kho miễn phí của hãng. Theme nền video để GPU lo phần giải mã. |
| **Pin đồ không dây** | Chuột, phím, tai nghe, tay cầm. Thiết bị đang ngủ vẫn hiện mức pin gần nhất. |
| **Nghỉ cùng màn hình chính** | Windows tắt màn hình thì màn này tắt theo, sáng thì cùng sáng. Đêm tự giảm sáng theo giờ bạn đặt, thích thì tắt hẳn hay tạm dừng. |
| **Tự kết nối lại** | Rút ra cắm lại, máy ngủ dậy hay khởi động lại, màn tự lên, khỏi bấm gì. |
| **Thêm một màn phụ nữa** | Nhà có thêm màn nhỏ thì cho nó hiện giờ, thời tiết, hay bất cứ thứ gì lệnh của bạn in ra. [Cách làm](docs/SIDE-COLUMN.md) |

## Có cần AIDA64 không?

Không. Chỉ thiếu một nhóm: **nhiệt độ CPU, quạt case và bơm tản nước**. Windows chỉ cho driver kernel đọc mấy số này, mà mình cố tình không kèm driver nào, để khỏi vướng anti-cheat trong game hay tính năng memory integrity của Windows.

| Thông số | Chỉ Leopard Bar | Kèm AIDA64, HWiNFO hoặc LibreHardwareMonitor |
|---|:---:|:---:|
| CPU: tải, xung, công suất | Có ¹ | Có |
| GPU: tải, xung, VRAM, nhiệt độ, quạt, công suất | Có ² | Có |
| RAM, ổ đĩa, nhiệt độ ổ, mạng | Có | Có |
| Nhiệt độ CPU | Không ³ | Có |
| Điện áp CPU, quạt case, bơm | Không | Có |

Muốn có đủ thì mở một trong ba phần mềm đó và bật chia sẻ số liệu, Leopard Bar tự nhận. Trang Sources trong app có chỉ chỗ bật. HWiNFO và LibreHardwareMonitor đều miễn phí cho cá nhân, riêng HWiNFO bản miễn phí cứ 12 giờ lại ngừng chia sẻ. Hai cái này mình mới viết theo tài liệu và dữ liệu mẫu chứ chưa chạy thật, bạn dùng thì [kể mình nghe với](https://github.com/finnwasabi/leopard-bar/discussions).

<sub>¹ Công suất cần Windows 11 và CPU có báo số này. ² Công suất cần driver AMD hoặc NVIDIA. Mình đã thử trên RX 7800 XT, chưa có card NVIDIA để thử. ³ Vài CPU AMD có nhân đồ hoạ Radeon có thể đọc được, mình chưa thử.</sub>

## Nhẹ cỡ nào

Đo trên máy mình: Ryzen 7 5700X3D, RX 7800 XT, Windows 11, cắm màn thật. Phần trăm CPU tính trên cả máy, giống Task Manager. Máy bạn sẽ ra số khác.

| Trên màn | Khung hình | CPU | Bộ nhớ riêng |
|---|---:|---:|---:|
| Theme tĩnh có đồng hồ | khoảng 1 mỗi giây | **0,03 đến 0,05%** | 49 đến 52 MB |
| Theme nền video | 30 mỗi giây | **1,04 đến 1,59%** | 151 đến 161 MB |

[Cách đo và nhiều số hơn](docs/MEASUREMENTS.md) (tiếng Anh)

## Cài đặt

1. Tắt hẳn Jungle Leopard Display ở khay hệ thống, rồi tắt luôn mục tự chạy cùng Windows của nó. Mỗi lúc chỉ một app điều khiển được màn.
2. Tải **LeopardBar-Setup** ở [bản mới nhất](https://github.com/finnwasabi/leopard-bar/releases/latest) rồi mở lên. Không cần quyền admin, không cần cài .NET.
3. Vài giây sau màn sáng. Muốn chỉnh gì thì bấm con báo cạnh đồng hồ.

> [!NOTE]
> File cài chưa mua chứng chỉ ký mã nên Windows có thể chặn với dòng "Windows protected your PC". Bấm **More info**, rồi **Run anyway**. Còn ngại thì [kiểm tra file](SECURITY.md#check-a-download) trước khi mở.

| Màn | Mã USB | Tình trạng |
|---|---|---|
| Jungle Leopard 9.16" (HONGTAI `MONITOR`), firmware 3.2 | `33C3:7792` | Mình dùng hằng ngày |
| Cùng dòng | `33C3:7788` | App nhận ra, nhưng chưa thử |

**Màn của bạn an toàn.** App chỉ hỏi thông tin, chỉnh độ sáng, bật chế độ trực tiếp, gửi hình và xoá màn. Những lệnh ghi vào bộ nhớ của màn, khởi động lại hay nạp firmware thì trong code không hề có.

## Góp một tay

Gặp lỗi, có ý tưởng, làm được theme đẹp hay muốn gửi code, bạn cứ gửi, viết tiếng Việt thoải mái. Xem [CONTRIBUTING.md](CONTRIBUTING.md) trước nhé. Tò mò bên trong chạy ra sao thì có [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
