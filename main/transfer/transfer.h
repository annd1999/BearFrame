#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/* S5: monitor host write activity on the MSC volume. After the host has been
   idle for a moment, eject the medium (mount to APP), pick the newest image,
   then re-present the volume to the host.

   Decode/convert/display are added in later stages; this module currently
   performs the transfer-complete detection and selection plumbing. */
void transfer_start(void);

/* True after the initial USB image check and any required boot refresh finish. */
bool transfer_boot_ready(void);

/* Display a panel-native 960000-byte frame from a network worker. Uses the
   same EPD mutex as USB image processing and the BOOT button. */
bool transfer_display_bin(const uint8_t *data, size_t len);
/* Decode a temporary Android JPEG and show it without adding it to the album. */
bool transfer_display_jpeg(const uint8_t *data, size_t len);

/* Copy the last successfully refreshed native frame. Returns 0 until this
   boot has completed its first refresh; the panel itself has no readback. */
size_t transfer_frame_copy(uint8_t *out, size_t capacity);
uint32_t transfer_frame_revision(void);

/* Exclusive access to the FAT volume for stored slideshow frames. */
bool transfer_storage_begin(void);
void transfer_storage_end(void);
