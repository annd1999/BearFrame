#include "wireless_diag.h"
#include "ble_diag.h"
#include "wifi_credentials.h"
#include "network_api.h"
#include "transfer.h"

#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <time.h>

#include "esp_event.h"
#include "esp_log.h"
#include "esp_netif.h"
#include "esp_wifi.h"
#include "esp_netif_ip_addr.h"
#include "esp_netif_sntp.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

static const char *TAG = "wireless-diag";
static bool s_has_credentials;
static volatile bool s_wifi_ready;
static volatile bool s_connected;
static volatile bool s_ignore_next_disconnect;
static unsigned s_retries;
static wifi_ap_record_t s_scan_records[32];
static portMUX_TYPE s_scan_lock = portMUX_INITIALIZER_UNLOCKED;
static volatile uint16_t s_scan_count;
static volatile bool s_scan_running;
static bool s_time_started;
static volatile bool s_retry_pending;

void wireless_diag_print_status(void)
{
    if (!s_connected) {
        printf("WIFI STATUS OFFLINE\r\n");
        return;
    }
    esp_netif_t *netif = esp_netif_get_handle_from_ifkey("WIFI_STA_DEF");
    esp_netif_ip_info_t info;
    if (netif == NULL || esp_netif_get_ip_info(netif, &info) != ESP_OK) {
        printf("WIFI STATUS OFFLINE\r\n");
        return;
    }
    printf("WIFI STATUS IP=" IPSTR "\r\n", IP2STR(&info.ip));
}

static void retry_task(void *arg)
{
    (void)arg;
    vTaskDelay(pdMS_TO_TICKS(10000));
    s_retry_pending = false;
    if (s_has_credentials && !s_connected) esp_wifi_connect();
    vTaskDelete(NULL);
}

void wireless_diag_credentials_updated(void)
{
    /* Initial provisioning is picked up by scan_task's credentials loop. */
    if (!s_wifi_ready || !s_has_credentials) return;
    wifi_config_t credentials;
    if (!wifi_credentials_load(&credentials)) {
        printf("WIFI ERROR reconnect\r\n");
        return;
    }
    s_has_credentials = false; /* Suppress reconnect to the previous AP. */
    if (s_connected) {
        s_ignore_next_disconnect = true;
        if (esp_wifi_disconnect() != ESP_OK) s_ignore_next_disconnect = false;
    }
    s_connected = false;
    esp_err_t err = esp_wifi_set_config(WIFI_IF_STA, &credentials);
    memset(&credentials, 0, sizeof(credentials));
    if (err == ESP_OK) {
        s_retries = 0;
        s_has_credentials = true;
        err = esp_wifi_connect();
    }
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "switch to new Wi-Fi failed: %s", esp_err_to_name(err));
        printf("WIFI ERROR reconnect\r\n");
    }
}

void wireless_diag_scan_networks(void)
{
    if (!s_wifi_ready) {
        printf("WIFI ERROR not_ready\r\n");
        return;
    }
    printf("WIFI SCAN BEGIN\r\n");
    esp_err_t err = esp_wifi_scan_start(NULL, true);
    if (err != ESP_OK) {
        printf("WIFI ERROR scan\r\n");
        ESP_LOGE(TAG, "requested Wi-Fi scan failed: %s", esp_err_to_name(err));
        return;
    }
    uint16_t capacity = 32;
    err = esp_wifi_scan_get_ap_records(&capacity, s_scan_records);
    if (err != ESP_OK) {
        printf("WIFI ERROR scan_results\r\n");
        ESP_LOGE(TAG, "requested Wi-Fi results failed: %s", esp_err_to_name(err));
        return;
    }
    for (uint16_t i = 0; i < capacity; i++) {
        size_t length = strnlen((const char *)s_scan_records[i].ssid, 32);
        if (length == 0) continue; /* Hidden networks have no selectable name. */
        char ssid_hex[65];
        static const char digits[] = "0123456789abcdef";
        for (size_t j = 0; j < length; j++) {
            ssid_hex[j * 2] = digits[s_scan_records[i].ssid[j] >> 4];
            ssid_hex[j * 2 + 1] = digits[s_scan_records[i].ssid[j] & 15];
        }
        ssid_hex[length * 2] = '\0';
        printf("WIFI AP %s:%d:%d\r\n", ssid_hex, (int)s_scan_records[i].rssi,
               s_scan_records[i].authmode == WIFI_AUTH_OPEN ? 0 : 1);
    }
    printf("WIFI SCAN END\r\n");
}

bool wireless_diag_scan_to_text(char *out, size_t capacity)
{
    if (!s_wifi_ready || out == NULL || capacity < 128) return false;
    wifi_ap_record_t *records = malloc(sizeof(s_scan_records));
    if (records == NULL) return false;
    portENTER_CRITICAL(&s_scan_lock);
    uint16_t count = s_scan_count;
    memcpy(records, s_scan_records, sizeof(s_scan_records));
    portEXIT_CRITICAL(&s_scan_lock);
    size_t used = (size_t)snprintf(out, capacity, "WIFI SCAN BEGIN\n");
    static const char digits[] = "0123456789abcdef";
    for (uint16_t i = 0; i < count; i++) {
        size_t length = strnlen((const char *)records[i].ssid, 32);
        if (length == 0) continue;
        char hex[65];
        for (size_t j = 0; j < length; j++) {
            hex[j * 2] = digits[records[i].ssid[j] >> 4];
            hex[j * 2 + 1] = digits[records[i].ssid[j] & 15];
        }
        hex[length * 2] = 0;
        int written = snprintf(out + used, capacity - used, "WIFI AP %s:%d:%d\n",
            hex, (int)records[i].rssi,
            records[i].authmode == WIFI_AUTH_OPEN ? 0 : 1);
        if (written < 0 || (size_t)written >= capacity - used) {
            free(records); return false;
        }
        used += (size_t)written;
    }
    free(records);
    int tail = snprintf(out + used, capacity - used, "WIFI SCAN END\n");
    return tail > 0 && (size_t)tail < capacity - used;
}

static void refresh_scan_task(void *arg)
{
    (void)arg;
    vTaskDelay(pdMS_TO_TICKS(1200));
    wifi_ap_record_t *records = malloc(sizeof(s_scan_records));
    if (records != NULL && esp_wifi_scan_start(NULL, true) == ESP_OK) {
        uint16_t count = 32;
        if (esp_wifi_scan_get_ap_records(&count, records) == ESP_OK) {
            portENTER_CRITICAL(&s_scan_lock);
            memcpy(s_scan_records, records, sizeof(s_scan_records));
            s_scan_count = count;
            portEXIT_CRITICAL(&s_scan_lock);
        }
    }
    free(records);
    s_scan_running = false;
    vTaskDelete(NULL);
}

void wireless_diag_scan_async(void)
{
    if (!s_wifi_ready || s_scan_running) return;
    s_scan_running = true;
    if (xTaskCreate(refresh_scan_task, "wifi-rescan", 4096, NULL, 4, NULL) != pdPASS)
        s_scan_running = false;
}

static void wifi_event_handler(void *arg, esp_event_base_t base, int32_t id, void *data)
{
    (void)arg;
    if (base == WIFI_EVENT && id == WIFI_EVENT_STA_DISCONNECTED) {
        s_connected = false;
        if (s_ignore_next_disconnect) {
            s_ignore_next_disconnect = false;
            return;
        }
        if (!s_has_credentials) return;
        const wifi_event_sta_disconnected_t *event = data;
        ESP_LOGW(TAG, "LAN Wi-Fi disconnected: reason=%u", event->reason);
        if (s_retries++ < 5) {
            esp_wifi_connect();
        } else if (!s_retry_pending) {
            ESP_LOGW(TAG, "LAN Wi-Fi retry in 10 seconds");
            s_retry_pending = true;
            if (xTaskCreate(retry_task, "wifi-retry", 3072, NULL, 4, NULL) != pdPASS)
                s_retry_pending = false;
        }
    } else if (base == IP_EVENT && id == IP_EVENT_STA_GOT_IP) {
        const ip_event_got_ip_t *event = data;
        s_connected = true;
        s_retries = 0;
        ESP_LOGI(TAG, "LAN Wi-Fi connected, IP=" IPSTR, IP2STR(&event->ip_info.ip));
        network_api_start();
        if (!s_time_started) {
            setenv("TZ", "CST-8", 1);
            tzset();
            esp_sntp_config_t time_config = ESP_NETIF_SNTP_DEFAULT_CONFIG("pool.ntp.org");
            if (esp_netif_sntp_init(&time_config) == ESP_OK) s_time_started = true;
        }
    }
}

static void scan_done_handler(void *arg, esp_event_base_t base, int32_t id, void *data)
{
    (void)arg;
    (void)base;
    (void)id;
    const wifi_event_sta_scan_done_t *result = data;
    ESP_LOGI(TAG, "scan event: status=%lu results=%u",
             (unsigned long)result->status, result->number);
}

static void scan_task(void *arg)
{
    (void)arg;
    /* The boot image check can refresh the panel. Wait for that actual work
       instead of delaying every connection for a fixed minute. */
    ESP_LOGI(TAG, "waiting for initial EPD check before Wi-Fi startup");
    for (int checks = 0; checks < 300 && !transfer_boot_ready(); checks++)
        vTaskDelay(pdMS_TO_TICKS(200));
    vTaskDelay(pdMS_TO_TICKS(2000));
    esp_err_t err = esp_netif_init();
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "netif init: %s", esp_err_to_name(err));
        goto done;
    }
    err = esp_event_loop_create_default();
    if (err != ESP_OK && err != ESP_ERR_INVALID_STATE) {
        ESP_LOGE(TAG, "event loop: %s", esp_err_to_name(err));
        goto done;
    }
    if (esp_netif_create_default_wifi_sta() == NULL) {
        ESP_LOGE(TAG, "Wi-Fi netif creation failed");
        goto done;
    }
    esp_event_handler_instance_register(WIFI_EVENT, WIFI_EVENT_SCAN_DONE,
                                        scan_done_handler, NULL, NULL);
    esp_event_handler_instance_register(WIFI_EVENT, WIFI_EVENT_STA_DISCONNECTED,
                                        wifi_event_handler, NULL, NULL);
    esp_event_handler_instance_register(IP_EVENT, IP_EVENT_STA_GOT_IP,
                                        wifi_event_handler, NULL, NULL);
    wifi_init_config_t cfg = WIFI_INIT_CONFIG_DEFAULT();
    err = esp_wifi_init(&cfg);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "C5 Wi-Fi init: %s", esp_err_to_name(err));
        goto done;
    }
    err = esp_wifi_set_mode(WIFI_MODE_STA);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "set station mode: %s", esp_err_to_name(err));
        goto done;
    }
    err = esp_wifi_start();
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "C5 Wi-Fi start: %s", esp_err_to_name(err));
        goto done;
    }
    vTaskDelay(pdMS_TO_TICKS(500));
    uint8_t mac[6];
    err = esp_wifi_get_mac(WIFI_IF_STA, mac);
    if (err == ESP_OK) {
        ESP_LOGI(TAG, "C5 station MAC: %02x:%02x:%02x:%02x:%02x:%02x",
                 mac[0], mac[1], mac[2], mac[3], mac[4], mac[5]);
    } else {
        ESP_LOGE(TAG, "C5 station MAC request: %s", esp_err_to_name(err));
    }
    ESP_LOGI(TAG, "C5 link ready; scanning nearby Wi-Fi networks");
    err = esp_wifi_scan_start(NULL, true);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "Wi-Fi scan: %s", esp_err_to_name(err));
        goto done;
    }
    uint16_t count = 0;
    err = esp_wifi_scan_get_ap_num(&count);
    if (err == ESP_OK) {
        ESP_LOGI(TAG, "Wi-Fi scan complete: %u networks", count);
        uint16_t capacity = 32;
        if (esp_wifi_scan_get_ap_records(&capacity, s_scan_records) == ESP_OK)
            s_scan_count = capacity;
        ble_diag_start();
    } else {
        ESP_LOGE(TAG, "Wi-Fi scan count: %s", esp_err_to_name(err));
    }
    s_wifi_ready = true;
    wifi_config_t credentials;
    bool announced = false;
    while (!wifi_credentials_load(&credentials)) {
        if (!announced) {
            ESP_LOGI(TAG, "LAN Wi-Fi is unconfigured; run tools/wifi_setup.py on the PC");
            announced = true;
        }
        vTaskDelay(pdMS_TO_TICKS(1000));
    }
    err = esp_wifi_set_config(WIFI_IF_STA, &credentials);
    memset(&credentials, 0, sizeof(credentials));
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "LAN Wi-Fi configuration failed: %s", esp_err_to_name(err));
        goto done;
    }
    s_has_credentials = true;
    ESP_LOGI(TAG, "joining configured LAN Wi-Fi");
    err = esp_wifi_connect();
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "LAN Wi-Fi connection start failed: %s", esp_err_to_name(err));
    }
done:
    vTaskDelete(NULL);
}

void wireless_diag_start(void)
{
    if (xTaskCreate(scan_task, "wifi_scan", 8192, NULL, 5, NULL) != pdPASS) {
        ESP_LOGE(TAG, "could not create Wi-Fi scan task");
    }
}
