#pragma once
#include <stdbool.h>

/* Run a ten-second BLE discovery smoke test through the ESP32-C5. */
void ble_diag_start(void);
void ble_diag_transfer_result(bool success);
