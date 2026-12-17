# LAN frame manager

## Goal

A Windows user on the same LAN can select a PNG or JPEG, preview it, and send it to the 7.09-inch six-color frame from one executable. The manager shows whether the frame is reachable and whether a refresh is in progress.

## Existing constraints

- P4 and C5 are already joined to the LAN through ESP-Hosted; the frame currently has IP 192.168.1.45.
- The existing USB MSC image path owns the FAT volume during PC access, so the network path must avoid that volume.
- The panel expects exactly 960000 bytes: IC0 left 600 columns, then IC1 right 600 columns; each pair of pixels is packed high nibble then low nibble.
- The panel refresh takes about 40–50 seconds and must share the existing EPD mutex with USB refresh and the BOOT button.

## Design

- Firmware exposes `GET /api/status` and `POST /api/display` on port 80. A POST contains exactly 960000 bytes of native 4bpp data. The HTTP task receives into PSRAM and enqueues a display worker, returning a job number immediately. Status reports the current job, busy state, and last result.
- The PC app runs on Windows as one .NET Framework WinForms exe. It stores only the frame IP locally. It opens common image formats using System.Drawing, applies EXIF orientation, rotates landscape images to portrait, center-crops to 1200×1600, dithers to the six panel colors, packs the two-IC payload, and sends it over HTTP.
- The UI contains an IP field with Connect, a source image preview, a six-color processed preview, Send to frame, and a clear progress/status area. The color treatment is clean white with slate text and restrained blue actions; the panel's six colors appear in the preview legend.
- The manager polls status until the job finishes. It explains offline, invalid image, busy frame, transfer failure, and refresh failure in Chinese.
- Network images are displayed but not persisted; the existing USB image path remains the durable storage path. An authenticated, persistent library is later work.

## Verification

- Host-side image encoder checks exact output size and expected bytes for solid white and left/right color blocks.
- Firmware builds and flashes within the app partition.
- PC receives a valid status response over the LAN, uploads a test frame, and observes the job transition to complete.
- The existing USB and BLE startup paths still initialize.
