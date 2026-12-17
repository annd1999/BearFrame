#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

void network_api_start(void);
void network_api_playlist_start(void);
/* Takes ownership of a PSRAM JPEG buffer on success. */
bool network_api_temporary_photo(uint8_t *jpeg, size_t length);
