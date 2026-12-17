#pragma once

#include <stdbool.h>
#include <stddef.h>

/* Start a one-shot Wi-Fi scan through the ESP32-C5 co-processor. */
void wireless_diag_start(void);

/* Reply to WIFI SCAN on the debug UART with nearby APs, or an error line. */
void wireless_diag_scan_networks(void);
bool wireless_diag_scan_to_text(char *out, size_t capacity);
void wireless_diag_scan_async(void);

/* Apply newly saved credentials immediately when already connected. */
void wireless_diag_credentials_updated(void);

/* Report the current local address to the private USB setup protocol. */
void wireless_diag_print_status(void);
