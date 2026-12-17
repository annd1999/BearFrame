#pragma once
#include <stddef.h>
#include <stdint.h>
#include <stdbool.h>

bool wifi_credentials_save(const uint8_t *ssid, size_t ssid_len,
                           const uint8_t *password, size_t password_len);

#include "esp_wifi_types_generic.h"

bool wifi_credentials_start(void);
bool wifi_credentials_load(wifi_config_t *config);
