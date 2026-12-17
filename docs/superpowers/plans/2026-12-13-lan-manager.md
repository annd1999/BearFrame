# LAN Frame Manager Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** Build a Windows exe that sends images to the frame over the existing LAN.

**Architecture:** The PC converts an image to the panel's native 960000-byte payload. A small P4 HTTP API receives it in PSRAM and serializes refresh through the existing EPD lock.

**Tech Stack:** ESP-IDF 6.1 C, .NET Framework WinForms C#, Windows `csc.exe`.

**Spec:** `docs/superpowers/specs/2026-12-13-lan-manager.md`

## Global constraints

- Do not mount or write the MSC FAT volume from the network handler.
- Preserve the 1200×1600, two-controller payload layout and six valid color codes.
- Keep COM4 provisioning and ESP-Hosted P4/C5 configuration working.

## Review focus

- Wrong image byte count: reject before any refresh.
- Concurrent USB and LAN refresh: use the same EPD lock.
- Client disconnect during upload: release PSRAM and leave display unchanged.
- Landscape and EXIF rotation: preview and payload show the intended orientation.
- Offline or failed refresh: report a useful state in the manager.

## Tasks

### 1. Firmware API

- [x] Add `transfer_display_bin()` as the locked display entry point.
- [x] Add HTTP status and upload handlers with PSRAM buffering and a background refresh task.
- [x] Start the server after LAN IP acquisition; build and flash.
- [x] Verify status, invalid length, upload, and job completion over the LAN.

### 2. PC encoder and UI

- [x] Add encoder checks for exact payload size and controller order; see them fail before implementation.
- [x] Implement image normalization, six-color dither, and packing.
- [x] Build a WinForms connection, preview, send, and progress flow.
- [x] Compile a single exe and run the checks.

### 3. End-to-end delivery

- [x] Exercise the shared encoder and client against 192.168.1.45 and inspect the result.
- [x] Document startup and the limits of the first version.
