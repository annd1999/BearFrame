#include "wifi_credentials.h"
#include "wireless_diag.h"

#include <stdint.h>
#include <stdio.h>
#include <string.h>

#include "driver/uart.h"
#include "esp_log.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "nvs.h"

#define CONFIG_UART UART_NUM_0
#define LINE_MAX_BYTES 220

static const char *TAG = "wifi-setup";

static int hex_value(char ch)
{
    if (ch >= '0' && ch <= '9') return ch - '0';
    if (ch >= 'a' && ch <= 'f') return ch - 'a' + 10;
    if (ch >= 'A' && ch <= 'F') return ch - 'A' + 10;
    return -1;
}

static bool decode_hex(const char *src, uint8_t *dst, size_t capacity, size_t *length)
{
    size_t n = strlen(src);
    if ((n & 1) != 0 || n / 2 > capacity) return false;
    for (size_t i = 0; i < n / 2; i++) {
        int high = hex_value(src[i * 2]);
        int low = hex_value(src[i * 2 + 1]);
        if (high < 0 || low < 0) return false;
        dst[i] = (uint8_t)((high << 4) | low);
    }
    *length = n / 2;
    return true;
}

bool wifi_credentials_load(wifi_config_t *config)
{
    nvs_handle_t handle;
    if (nvs_open("lanwifi", NVS_READONLY, &handle) != ESP_OK) return false;
    char ssid[33] = {0};
    char password[64] = {0};
    size_t ssid_size = sizeof(ssid);
    size_t password_size = sizeof(password);
    esp_err_t a = nvs_get_str(handle, "ssid", ssid, &ssid_size);
    esp_err_t b = nvs_get_str(handle, "password", password, &password_size);
    nvs_close(handle);
    if (a != ESP_OK || b != ESP_OK || ssid_size < 2) return false;
    memset(config, 0, sizeof(*config));
    memcpy(config->sta.ssid, ssid, ssid_size - 1);
    memcpy(config->sta.password, password, password_size - 1);
    return true;
}

bool wifi_credentials_save(const uint8_t *ssid, size_t ssid_len,
                           const uint8_t *password, size_t password_len)
{
    if (ssid == NULL || password == NULL || ssid_len < 1 || ssid_len > 32 ||
        password_len > 63 || (password_len > 0 && password_len < 8) ||
        memchr(ssid, 0, ssid_len) != NULL ||
        memchr(password, 0, password_len) != NULL) return false;
    char name[33] = {0}, secret[64] = {0};
    memcpy(name, ssid, ssid_len);
    memcpy(secret, password, password_len);
    nvs_handle_t handle;
    esp_err_t err = nvs_open("lanwifi", NVS_READWRITE, &handle);
    if (err == ESP_OK) {
        err = nvs_set_str(handle, "ssid", name);
        if (err == ESP_OK) err = nvs_set_str(handle, "password", secret);
        if (err == ESP_OK) err = nvs_commit(handle);
        nvs_close(handle);
    }
    memset(secret, 0, sizeof(secret));
    return err == ESP_OK;
}

static void handle_line(char *line)
{
    if (strcmp(line, "WIFI PING") == 0) {
        printf("WIFI READY\r\n");
        return;
    }
    if (strcmp(line, "WIFI STATUS") == 0) {
        wireless_diag_print_status();
        return;
    }
    if (strcmp(line, "WIFI SCAN") == 0) {
        wireless_diag_scan_networks();
        return;
    }
    if (strncmp(line, "WIFI SET ", 9) != 0) return;
    char *ssid_hex = line + 9;
    char *separator = strchr(ssid_hex, ':');
    if (separator == NULL) {
        printf("WIFI ERROR format\r\n");
        return;
    }
    *separator = '\0';
    char *password_hex = separator + 1;
    uint8_t ssid[33] = {0};
    uint8_t password[64] = {0};
    size_t ssid_len = 0, password_len = 0;
    if (!decode_hex(ssid_hex, ssid, 32, &ssid_len) || ssid_len == 0 ||
        !decode_hex(password_hex, password, 63, &password_len) ||
        (password_len > 0 && password_len < 8)) {
        printf("WIFI ERROR credentials\r\n");
        return;
    }
    bool saved = wifi_credentials_save(ssid, ssid_len, password, password_len);
    memset(password, 0, sizeof(password));
    memset(line, 0, LINE_MAX_BYTES);
    if (saved) {
        ESP_LOGI(TAG, "LAN Wi-Fi credentials saved to NVS");
        printf("WIFI SAVED\r\n");
        wireless_diag_credentials_updated();
    } else {
        ESP_LOGE(TAG, "NVS write failed");
        printf("WIFI ERROR storage\r\n");
    }
}

static void uart_task(void *arg)
{
    (void)arg;
    char line[LINE_MAX_BYTES] = {0};
    size_t used = 0;
    for (;;) {
        uint8_t byte;
        if (uart_read_bytes(CONFIG_UART, &byte, 1, pdMS_TO_TICKS(100)) != 1) continue;
        if (byte == '\r' || byte == '\n') {
            if (used > 0) {
                line[used] = '\0';
                handle_line(line);
                memset(line, 0, sizeof(line));
                used = 0;
            }
        } else if (used < sizeof(line) - 1) {
            line[used++] = (char)byte;
        } else {
            memset(line, 0, sizeof(line));
            used = 0;
        }
    }
}

bool wifi_credentials_start(void)
{
    esp_err_t err = uart_driver_install(CONFIG_UART, 1024, 0, 0, NULL, 0);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "UART RX start failed: %s", esp_err_to_name(err));
        return false;
    }
    if (xTaskCreate(uart_task, "wifi_setup", 4096, NULL, 4, NULL) != pdPASS) {
        ESP_LOGE(TAG, "UART RX task start failed");
        return false;
    }
    ESP_LOGI(TAG, "LAN Wi-Fi setup ready on debug COM port");
    return true;
}
