# 桌面端更新发布

“设置 → 其他 → 软件更新”读取 HTTPS 更新清单。发布仓库确定后，将清单的固定 URL 写入 `pc-manager/src/AppUpdate.cs` 的 `FeedUrl`，或在可执行文件旁放置 `update-feed.txt`（内容为清单 URL）。

清单格式：

```json
{
  "version": "1.0.1",
  "url": "https://example.com/BearFrame-1.0.1.exe",
  "sha256": "64位十六进制SHA-256",
  "firmware_version": "2026-12-17",
  "firmware_usb_required": true
}
```

先上传新版 EXE，再计算其 SHA-256 并更新清单。桌面程序发现更高版本后自动下载并验证哈希，然后提示安装。`firmware_usb_required` 为 true 时提示连接相框 DEBUG/TTL USB-C；现有相框只有 factory 应用分区，尚不支持 Wi-Fi OTA，不能用此清单直接推送固件。
