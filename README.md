# ESP32-P4 USB MSC 图片拖放显示示例 / Image Drop-and-Display

面向 **7.09″ 1200×1600 六色 EPD（NT61522 ×2）** 的 ESP32-P4 示例：把开发板枚举成
一个 **USB 大容量存储（MSC）U 盘**，用户把 PNG/JPG 拖进该磁盘后，固件自动弹出磁盘、
读取图片、方向归一 + 居中裁剪到面板原生 1200×1600、六色抖动量化，并刷新到 EPD。

An ESP32-P4 example for the **7.09″ 1200×1600 six-color EPD (NT61522 ×2)**: the board
enumerates as a **USB Mass Storage (MSC) disk**. Drop a PNG/JPG onto the disk; the
firmware ejects the disk, decodes the image, normalizes orientation + center-crops to the
native 1200×1600 canvas, quantizes to the 6-color palette with dithering, and refreshes
the panel.

> **色彩说明 / Color note**：本示例**未做算法校色(color calibration)**处理。六色墨水屏的
> **色彩表达能力有限(limited color gamut)**，且**受环境温度(ambient temperature)影响**；
> 若对**色彩准确度(color accuracy)**有更高要求，建议自行探索并实现相关校色算法。
>
> This example does **not** apply algorithmic color calibration. A six-color e-paper
> panel has a **limited color gamut** and is **affected by ambient temperature**; if you
> need higher color accuracy, please explore and implement your own calibration algorithm.

---

## 功能 / Features

- **USB MSC 拖放**：内部 14 MB `msc` 分区（可换成 SD 卡）作为 U 盘暴露给 PC；
  写入完成后自动“弹出 → 处理 → 重新枚举”。
  
> 运行时支持**热插拔(hot-plug) SD 卡**，自动切换 MSC 介质(medium)
    为 **SD 卡或内部 FLASH**：

    插入可用的 FAT/FAT32 文件系统格式的 SD 卡后，切换为 SD 卡；
    
    拔出SD卡后回退到内部 FLASH；
    
    约每 3 秒轮询(poll)一次，切换时MSC设备可自动弹出/重新枚举。

- **图片类型按内容识别**：按文件头魔数区分 PNG / JPEG，扩展名写错（如 `.png` 实为
  JPEG）也能正确解码。
- **JPEG 解码链**：硬件 JPEG 优先；失败回退 `esp_new_jpeg` / TJpgDec / stb_image；
  算术编码与无损由 `libjpeg-turbo` 处理。大图（>4 MP）按 N/8 缩放解码到刚好覆盖面板。
- **PNG 解码**：`libpng` 全图解码（RGBA/RGB/灰度/调色板/16 位/隔行，alpha 合成白底）。
- **统一后处理**：方向归一（长边→1600，横图旋转）→ 居中 cover → 六色
  Floyd–Steinberg 抖动 → 打包 960000 B 帧缓冲 → 送屏刷新。
- **BOOT 长按刷白**：按住 BOOT ≥ 3 秒触发一次全屏白刷新。
- **SD 卡热切换**：插入 FAT/FAT32 SD 卡时 MSC 介质切换为 SD 卡，拔出后回到内部 Flash。

> 图片仅在 RAM 中解码，**不修改源文件、不写回 BIN**。

---

## 硬件 / Hardware

| 项目 | 说明 |
| --- | --- |
| MCU | ESP32-P4，16 MB Flash + 32 MB PSRAM |
| 面板 | 7.09″ 六色 EPD，1200×1600，NT61522 ×2 |
| EPD 接口 | 4-wire SPI + RST/BUSY/DC，双片选（CSB_M / CSB_S） |
| 主机接口 | USB 高速设备（MSC），P4 内置 HS PHY |
| 可选存储 | SD 卡（SDMMC slot 0，4-bit）作为 MSC 介质 |

引脚映射见 [`main/bsp/board_pins.h`](./main/bsp/board_pins.h)，请按实际接线修改后再编译。

Pin mapping is in [`main/bsp/board_pins.h`](./main/bsp/board_pins.h); adjust it to your
own wiring before building.

---

## 构建 / Build

需要 ESP-IDF **v6.1**（组件通过 `main/idf_component.yml` 自动拉取）。

```bash
# 在工程目录下 (this project directory)
idf.py set-target esp32p4
idf.py build
idf.py -p <PORT> flash monitor
```

分区表（[`partitions.csv`](./partitions.csv)）：16 MB Flash = 1.875 MB app + 14 MB `msc`。

> 关键配置：`CONFIG_WL_SECTOR_MODE_SAFE=y`（wear levelling 必须用 SAFE，否则大文件写入
> 可能出现 4 KB 数据错位）；`CONFIG_TINYUSB_MSC_BUFSIZE=8192`；`CONFIG_FATFS_LFN_HEAP=y`。

---

## 使用 / Usage

### OSPTEK P4+C5 局域网配置

本地版本通过板载 SDIO 将 P4 连接到 C5。C5 需已刷入与主机组件匹配的
ESP-Hosted v2.12.9 固件。首次连接局域网时，将 DEBUG/TTL USB-C 接电脑，关闭占用
COM 口的串口监视器，打开 [PC 管理器](./pc-manager/README.md) 的“设备与 Wi-Fi”页面：
选择 COM 端口，搜索相框附近的 Wi-Fi，从下拉列表中选择网络并输入密码。相框开机后
约一分钟才完成首屏刷新和无线初始化；此前搜索会提示尚未就绪。

也可在工程目录运行命令行配网工具，手动输入网络名称：

```powershell
& 'C:\Espressif\tools\python\v6.1\venv\Scripts\python.exe' tools\wifi_setup.py --port COM4
```

脚本在电脑本地提示输入 SSID 和密码，密码不会写进源码或显示在终端。固件把配置
保存到 NVS，连接 Wi-Fi，并通过串口打印局域网 IP。重新上电后
会使用已保存的配置。仅检查串口配网通道可添加 `--check`，无需输入密码。

目前已验证 C5 的 Wi-Fi 扫描和 BLE 扫描；新增的 PC 列表搜索与切换协议已通过编译，
仍需在连接实体相框后验证。
完成配网后，可运行 [`pc-manager/EInkFrameManager.exe`](./pc-manager/EInkFrameManager.exe)
通过局域网查看状态、预览六色图片并发送显示。首次版本的网络图片只在 RAM 中显示，
不会写入 USB 磁盘；使用方式见 [`pc-manager/README.md`](./pc-manager/README.md)。

### USB 图片传输

1. 用 USB 连接开发板，Windows/Linux/macOS 会识别出一个可移动磁盘。
2. 把一张 PNG 或 JPG 复制到该磁盘。
3. 固件在写入空闲后自动弹出磁盘，处理并刷新 EPD（刷新约需数十秒）。
4. 刷新完成后磁盘重新出现，可继续拖入下一张。

插入 SD 卡时，磁盘内容来自 SD 卡；拔出 SD 卡后自动切回内部 Flash。

| ![img1](images/img1.JPG) | ![img2](images/img2.JPG) |
| ------------------------ | ------------------------ |

---

## 目录结构 / Layout

```text
esp32p4-nt61522-usb-msc-image-upload/
├── CMakeLists.txt
├── partitions.csv
├── sdkconfig / sdkconfig.defaults
├── patches/                       # 对 managed component 的必要补丁
└── main/
    ├── CMakeLists.txt
    ├── idf_component.yml
    ├── main.c                     # 入口
    ├── bsp/board_pins.h           # 引脚映射
    ├── epd/                       # NT61522 ×2 EPD 驱动
    ├── storage/                   # USB MSC + FAT/WL + SD/Flash 介质管理
    ├── transfer/                  # 写入检测、弹出/接管、选图与刷新流程
    └── image/                     # JPEG/PNG 解码 → 方向归一 + cover + 抖动
```

---

## 说明 / Notes

### JPEG 解码支持 / JPEG format support

- **编码结构(encoding structure)**：基线(baseline, SOF0)、扩展顺序(extended sequential, SOF1)、渐进式(progressive, SOF2)、算术编码渐进式(arithmetic progressive, SOF10)
- **算术编码(arithmetic coding)**：SOF9 / SOF10 / SOF11
- **无损(lossless)**：SOF3 / SOF11
- **采样/色彩(sampling / color)**：8-bit；灰度(grayscale)或彩色(color，如 YCbCr / RGB)，统一转换为(convert to) RGB888 后处理
- **不支持(not supported)**：分层／差分(hierarchical / differential，DHP + SOF5/6/7/13/14/15)、12-bit

> 解码时硬件 JPEG(hardware JPEG)优先，失败后按码流模式回退(fallback)到 `esp_new_jpeg` / TJpgDec / stb_image / `libjpeg-turbo`。

### PNG 解码支持 / PNG format support

- **交错(interlacing)**：非交错(non-interlaced)、Adam7 交错(Adam7 interlaced)
- **颜色类型(color type)**：灰度(grayscale)、灰度+Alpha(gray+alpha)、RGB、RGBA、调色板(palette)
- **位深(bit depth)**：1 / 2 / 4 / 8 / 16-bit
- 带 Alpha 的图片会合成(composite)到**白色背景(white background)**

### 分辨率建议 / Resolution recommendation

- **推荐图片分辨率与面板原生(native) 1200×1600 接近**（例如 1200×1600，或同比例(same aspect ratio) 3:4 的尺寸）。这样最清晰、处理最快、内存占用(memory usage)也最小。
- 管线(pipeline)会把长边(long edge)归一到(normalize to) 1600 并**居中 cover 裁剪(center cover-crop)**到 1200×1600：
  - 宽高比(aspect ratio)与 3:4 不一致的图片会被**居中裁剪(center-cropped)**，边缘(edge)内容可能被裁掉，建议使用同比例图片；
  - 分辨率过大(如 > 4 MP)时 JPEG 会降采样(downscale)，画质(quality)会变软(softer)；
  - 超大(large) **渐进式(progressive)** JPEG 需要整幅(full-image) DCT 系数(coefficient)缓冲(buffer)，可能超出(exceed) PSRAM，建议缩小(resize)或另存为(save as) baseline；
  - 超大(oversized) PNG 会在解码前(pre-decode)预检(pre-check)，超出可用内存(available memory)会给出提示。

### 内部 Flash 写入速度 / Internal flash write speed

- 内部 `msc` 分区经 **wear levelling(磨损均衡)** 写入，每次写入前会擦除对应的 **4 KB 扇区(4 KB sector)**（单次约 40–80 ms），因此大文件写入约 **100 KB/s**。
- 擦除量≈写入量，**与 FAT 簇大小(cluster size)无关**；调大簇或把 WL 扇区(wear-levelling sector)改成 4096 都**无法突破**该上限（实测 4096 扇区同样受 4 KB 擦除带宽限制）。
- 大图或频繁拷贝建议使用 **SD 卡(SD card)**（实测约 1.6 MB/s，且掉电保存）；内部 Flash 作为无 SD 卡时的**兜底(fallback)**。
- **若 MSC 使用内部 FLASH，写入/拷贝较慢属于正常现象**，请**耐心等待(be patient)**——进度条可能长时间不动，文件最终会写入完成。
- If the MSC uses the **internal flash**, slow writing/copying is **normal** — please **wait patiently** (the progress bar may stall for a while; the file will eventually finish).

- 本工程为示例参考代码(sample reference code)，请根据实际硬件(hardware)核对(check)引脚(pin)、面板型号(panel model)与接口(interface)。

## 相框独立轮播与 PC 管理

`pc-manager` 中的 小熊画集可把照片转换为面板原生六色数据，上传到相框当前的 FAT 存储（内部 flash 或 SD 卡）。设备会把轮播计划保存在 NVS，电脑关闭后继续按顺序或随机播放；也可设置 1 分钟以上的间隔和每天的播放时段。指定时段需要 Wi-Fi 联网校时，全天轮播不依赖时钟。设备必须保持通电。相框切换内部 flash / SD 卡后，应重新上传计划。

新增局域网接口：`POST /api/photo`（960000 字节，`X-Photo-Slot: 0..31`）、`POST /api/plan`（8 字节计划）、`POST /api/next`、`GET /api/storage`；`GET /api/status` 增加轮播、当前照片和刷新状态。上传期间固件会临时取得 USB 存储介质的控制权，电脑端 USB 磁盘会短暂断开。`POST /api/display` 仍只立即显示，不持久保存。

`GET /api/frame` 回传本次开机后最近一次成功刷新的六色原生画面（960000 字节），`GET /api/status` 的 `frame_revision` 在每次成功刷新后递增。无线发送、轮播、USB 导入和 BOOT 键清屏共用此画面缓存。墨水屏断电后会保留旧画面，但不支持反读；设备重启后、首次刷新前，此接口返回 404。

番茄钟运行时，每次相框刷新照片都会在画面右上角绘制当时剩余时间的圆形倒计时；提示音使用内置的吉他 MP3。相框还提供 `GET /api/wifi/scan` 和 `POST /api/wifi/connect`，让已连接的 PC 无线选择其他 Wi-Fi，凭据保存在相框 NVS 中。

Android 临时传图使用 C5 的 BLE GATT 服务，首次配对后保留绑定信息。收到 JPEG 后显示两分钟，再恢复播放计划；没有播放计划时清屏。Android 端位于工作区的 `android-sender` 目录。

刷入本目录 `build` 生成的新固件后，PC 端才可保存计划。首次使用建议先在 PC 应用的“设备与 Wi-Fi”确认相框连接和剩余空间，然后在“播放计划”中上传。没有连接实物的构建环境只能验证固件编译与 PC 端功能，无法验证真实屏幕的刷新时长、色彩或 SD 卡插拔行为。


