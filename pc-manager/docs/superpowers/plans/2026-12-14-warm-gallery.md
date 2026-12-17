# Warm Gallery Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deliver a working warm gallery UI for the Windows manager.

**Architecture:** Keep the existing frame encoder and HTTP client. Add a local folder-backed album library, a serial Wi-Fi provisioning helper, and a responsive main form with gallery and device pages.

**Tech Stack:** C#, .NET Framework, Windows Forms, System.Drawing, System.IO.Ports.

**Spec:** `DESIGN.md`

## Global Constraints

- Existing six-color payload format and HTTP endpoints remain compatible.
- No calendar, weather, family sharing, or PC-only slideshow control.
- Gallery files live under the user's LocalApplicationData folder.

## Review Focus

- Importing duplicate names must not overwrite an existing photo.
- A corrupt image must show an error without closing the app.
- Disconnecting during upload must leave the UI usable.
- Invalid Wi-Fi credentials must be rejected before serial transmission.
- A missing COM port must show a useful error.

---

### Task 1: Local gallery

**Files:** Create `src/GalleryStore.cs`; modify `src/MainForm.cs`.

- [x] Add safe album names, photo import, and photo enumeration.
- [x] Build gallery cards and selection flow.
- [x] Verify duplicate imports and bad image behavior.

### Task 2: Device setup and visual system

**Files:** Create `src/WifiProvisioner.cs`; modify `src/MainForm.cs`.

- [x] Add warm-white responsive layout and serif headings.
- [x] Add device connection and serial Wi-Fi setup.
- [x] Compile, launch, and verify gallery and device pages.

### Task 3: Distribution preparation

**Files:** Modify `README.md`; add `build.ps1`.

- [x] Document local gallery and Wi-Fi setup.
- [x] Provide repeatable build output for this version.
- [x] Run existing encoder check and local gallery validation. Hardware checks await a connected frame.
