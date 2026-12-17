#include "network_api.h"

#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <sys/stat.h>

#include "board_pins.h"
#include "audio_player.h"
#include "ble_diag.h"
#include "wifi_credentials.h"
#include "wireless_diag.h"
#include "image_convert.h"
#include "esp_heap_caps.h"
#include "esp_http_server.h"
#include "esp_log.h"
#include "esp_system.h"
#include "esp_timer.h"
#include "esp_vfs_fat.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "nvs.h"
#include "lwip/sockets.h"
#include "storage.h"
#include "transfer.h"

#define FRAME_BYTES 960000
#define MAX_SLOTS 32
#define PLAN_MAGIC 0x504C414Eu

typedef struct {
    uint32_t magic;
    uint16_t interval_seconds;
    uint8_t count;
    uint8_t shuffle;
    uint8_t start_hour;
    uint8_t end_hour;
    uint8_t enabled;
} saved_plan_t;

typedef struct {
    uint8_t *frame;
    uint32_t job;
} display_job_t;

static const char *TAG = "network-api";
static httpd_handle_t s_server;
static bool s_discovery_started;

static void discovery_task(void *arg)
{
    (void)arg;
    int fd = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (fd < 0) { vTaskDelete(NULL); return; }
    struct sockaddr_in local = {
        .sin_family = AF_INET,
        .sin_port = htons(32323),
        .sin_addr.s_addr = htonl(INADDR_ANY),
    };
    if (bind(fd, (struct sockaddr *)&local, sizeof(local)) != 0) {
        close(fd);
        vTaskDelete(NULL);
        return;
    }
    for (;;) {
        char message[48];
        struct sockaddr_in sender;
        socklen_t sender_size = sizeof(sender);
        int count = recvfrom(fd, message, sizeof(message), 0,
                             (struct sockaddr *)&sender, &sender_size);
        if (count == 20 && memcmp(message, "DOUGLONG_DISCOVER_V1", 20) == 0) {
            static const char reply[] = "DOUGLONG_FRAME_V1";
            sendto(fd, reply, sizeof(reply) - 1, 0,
                   (struct sockaddr *)&sender, sender_size);
        }
    }
}
static portMUX_TYPE s_state_lock = portMUX_INITIALIZER_UNLOCKED;
static bool s_busy;
static bool s_last_ok;
static uint32_t s_job;
static int s_phase;
static int64_t s_refresh_started_ms;
static saved_plan_t s_plan;
static int s_current_slot = -1;
static int s_last_error;
static uint8_t s_next_index;
static bool s_next_requested;
static int64_t s_next_due_ms;
static int64_t s_ble_until_ms;
static int s_resume_slot = -1;

typedef struct {
    uint8_t *jpeg;
    size_t length;
    uint32_t job;
} temporary_job_t;

static void slot_path(int slot, char *path, size_t length)
{
    snprintf(path, length, MSC_MOUNT_POINT "/F%02d.BIN", slot);
}

static bool begin_job(uint32_t *job)
{
    bool started = false;
    portENTER_CRITICAL(&s_state_lock);
    if (!s_busy) {
        s_busy = true;
        s_phase = 1;
        *job = ++s_job;
        started = true;
    }
    portEXIT_CRITICAL(&s_state_lock);
    return started;
}

static void finish_job(bool ok, int error)
{
    portENTER_CRITICAL(&s_state_lock);
    s_last_ok = ok;
    s_last_error = error;
    s_busy = false;
    s_phase = 0;
    portEXIT_CRITICAL(&s_state_lock);
}

static bool save_plan(void)
{
    nvs_handle_t h;
    if (nvs_open("playback", NVS_READWRITE, &h) != ESP_OK) return false;
    esp_err_t err = nvs_set_blob(h, "plan", &s_plan, sizeof(s_plan));
    if (err == ESP_OK) err = nvs_commit(h);
    nvs_close(h);
    return err == ESP_OK;
}

static void load_plan(void)
{
    nvs_handle_t h;
    size_t size = sizeof(s_plan);
    if (nvs_open("playback", NVS_READONLY, &h) != ESP_OK) return;
    esp_err_t err = nvs_get_blob(h, "plan", &s_plan, &size);
    nvs_close(h);
    if (err != ESP_OK || size != sizeof(s_plan) || s_plan.magic != PLAN_MAGIC ||
        s_plan.count > MAX_SLOTS || s_plan.interval_seconds < 60) {
        memset(&s_plan, 0, sizeof(s_plan));
    }
}

static void get_state(uint32_t *job, bool *busy, bool *last_ok)
{
    portENTER_CRITICAL(&s_state_lock);
    *job = s_job;
    *busy = s_busy;
    *last_ok = s_last_ok;
    portEXIT_CRITICAL(&s_state_lock);
}

static esp_err_t status_handler(httpd_req_t *request)
{
    uint32_t job;
    bool busy, last_ok;
    get_state(&job, &busy, &last_ok);
    char body[800];
    audio_player_status_t audio = audio_player_status();
    pomodoro_status_t pomo = pomodoro_status();
    saved_plan_t plan = s_plan;
    int current = s_current_slot;
    int error = s_last_error;
    int phase = s_phase;
    int elapsed = phase == 2 ?
        (int)((esp_timer_get_time() / 1000 - s_refresh_started_ms) / 1000) : 0;
    time_t wall = time(NULL);
    snprintf(body, sizeof(body),
             "{\"device\":\"OSPTEK-EPD-709\",\"width\":1200,\"height\":1600,"
             "\"job\":%lu,\"busy\":%s,\"last_ok\":%s,\"frame_revision\":%lu,"
             "\"plan_count\":%u,\"plan_enabled\":%s,\"current_slot\":%d,"
             "\"interval_seconds\":%u,\"last_error\":%d,\"clock_ready\":%s,"
             "\"phase\":%d,\"refresh_elapsed_seconds\":%d,"
             "\"audio_ready\":%s,\"audio_available\":%s,\"audio_playing\":%s,"
             "\"audio_paused\":%s,\"audio_loop\":%s,\"audio_volume\":%u,"
             "\"audio_format\":%u,\"audio_position\":%lu,\"audio_error\":%d,"
             "\"pomo_running\":%s,\"pomo_paused\":%s,\"pomo_resting\":%s,"
             "\"pomo_remaining\":%lu,\"pomo_done\":%u,\"pomo_cycles\":%u,"
             "\"pomo_focus\":%u,\"pomo_rest\":%u,\"pomo_volume\":%u,\"color_mode\":%u}",
             (unsigned long)job, busy ? "true" : "false", last_ok ? "true" : "false",
             (unsigned long)transfer_frame_revision(),
             plan.count, plan.enabled ? "true" : "false", current,
             plan.interval_seconds, error, wall > 1577836800 ? "true" : "false",
             phase, elapsed,
             audio.ready ? "true" : "false", audio.available ? "true" : "false",
             audio.playing ? "true" : "false", audio.paused ? "true" : "false",
             audio.loop ? "true" : "false", audio.volume, audio.format,
             (unsigned long)audio.position_seconds, audio.error,
             pomo.running ? "true" : "false", pomo.paused ? "true" : "false",
             pomo.resting ? "true" : "false",
             (unsigned long)pomo.remaining_seconds, pomo.cycles_done,
             pomo.cycles, pomo.focus_minutes, pomo.rest_minutes, pomo.volume,
             (unsigned)image_get_color_mode());
    httpd_resp_set_type(request, "application/json; charset=utf-8");
    return httpd_resp_sendstr(request, body);
}

static esp_err_t frame_handler(httpd_req_t *request)
{
    uint8_t *frame = heap_caps_malloc(FRAME_BYTES,
                                      MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT);
    if (frame == NULL) {
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "No frame memory");
        return ESP_OK;
    }
    if (transfer_frame_copy(frame, FRAME_BYTES) != FRAME_BYTES) {
        heap_caps_free(frame);
        httpd_resp_send_err(request, HTTPD_404_NOT_FOUND, "No frame refreshed since boot");
        return ESP_OK;
    }
    httpd_resp_set_type(request, "application/octet-stream");
    esp_err_t result = ESP_OK;
    for (size_t offset = 0; offset < FRAME_BYTES; offset += 4096) {
        size_t count = FRAME_BYTES - offset;
        if (count > 4096) count = 4096;
        result = httpd_resp_send_chunk(request, (const char *)frame + offset, count);
        if (result != ESP_OK) break;
    }
    if (result == ESP_OK) result = httpd_resp_send_chunk(request, NULL, 0);
    heap_caps_free(frame);
    return result;
}

static esp_err_t wifi_scan_handler(httpd_req_t *request)
{
    char *body = malloc(4096);
    if (body == NULL || !wireless_diag_scan_to_text(body, 4096)) {
        free(body);
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "Wi-Fi scan failed");
        return ESP_OK;
    }
    httpd_resp_set_type(request, "text/plain; charset=utf-8");
    esp_err_t result = httpd_resp_sendstr(request, body);
    free(body);
    if (result == ESP_OK) wireless_diag_scan_async();
    return result;
}

static void wifi_switch_task(void *arg)
{
    (void)arg;
    vTaskDelay(pdMS_TO_TICKS(1000));
    wireless_diag_credentials_updated();
    vTaskDelete(NULL);
}

static esp_err_t wifi_connect_handler(httpd_req_t *request)
{
    uint8_t body[97];
    size_t length = request->content_len;
    if (length < 3 || length > sizeof(body)) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Invalid Wi-Fi credentials");
        return ESP_OK;
    }
    size_t received = 0;
    while (received < length) {
        int n = httpd_req_recv(request, (char *)body + received, length - received);
        if (n <= 0) break;
        received += (size_t)n;
    }
    bool valid = received == length && length == (size_t)body[0] + body[1] + 2 &&
        wifi_credentials_save(body + 2, body[0], body + 2 + body[0], body[1]);
    memset(body, 0, sizeof(body));
    if (!valid) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Invalid Wi-Fi credentials");
        return ESP_OK;
    }
    xTaskCreate(wifi_switch_task, "wifi-switch", 3072, NULL, 4, NULL);
    return httpd_resp_sendstr(request, "ok");
}

static esp_err_t color_mode_handler(httpd_req_t *request)
{
    char value;
    if (request->content_len != 1 || httpd_req_recv(request, &value, 1) != 1 ||
        (value != '0' && value != '1')) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Expected color mode 0 or 1");
        return ESP_OK;
    }
    if (!image_set_color_mode(value == '1' ? IMAGE_COLOR_ATKINSON :
                                         IMAGE_COLOR_FLOYD_STEINBERG)) {
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "Could not save color mode");
        return ESP_OK;
    }
    return httpd_resp_sendstr(request, "ok");
}

static void display_worker(void *argument)
{
    display_job_t *work = argument;
    ESP_LOGI(TAG, "display job %lu started", (unsigned long)work->job);
    portENTER_CRITICAL(&s_state_lock);
    s_phase = 2;
    s_refresh_started_ms = esp_timer_get_time() / 1000;
    portEXIT_CRITICAL(&s_state_lock);
    bool ok = transfer_display_bin(work->frame, FRAME_BYTES);
    heap_caps_free(work->frame);
    finish_job(ok, ok ? 0 : 3);
    ESP_LOGI(TAG, "display job %lu %s", (unsigned long)work->job,
             ok ? "complete" : "failed");
    free(work);
    vTaskDelete(NULL);
}

static void temporary_worker(void *argument)
{
    temporary_job_t *work = argument;
    portENTER_CRITICAL(&s_state_lock);
    s_phase = 2;
    s_refresh_started_ms = esp_timer_get_time() / 1000;
    portEXIT_CRITICAL(&s_state_lock);
    bool ok = transfer_display_jpeg(work->jpeg, work->length);
    heap_caps_free(work->jpeg);
    if (ok) {
        s_resume_slot = s_current_slot;
        s_current_slot = -1;
        s_ble_until_ms = esp_timer_get_time() / 1000 + 120000;
    }
    finish_job(ok, ok ? 0 : 3);
    ble_diag_transfer_result(ok);
    free(work);
    vTaskDelete(NULL);
}

bool network_api_temporary_photo(uint8_t *jpeg, size_t length)
{
    if (jpeg == NULL || length == 0 || length > 1048576) return false;
    temporary_job_t *work = malloc(sizeof(*work));
    if (work == NULL) return false;
    if (!begin_job(&work->job)) { free(work); return false; }
    work->jpeg = jpeg;
    work->length = length;
    if (xTaskCreate(temporary_worker, "ble_photo", 12288, work, 5, NULL) != pdPASS) {
        finish_job(false, 3);
        free(work);
        return false;
    }
    return true;
}

static esp_err_t display_handler(httpd_req_t *request)
{
    if (request->content_len != FRAME_BYTES) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST,
                            "Expected exactly 960000 native EPD bytes");
        return ESP_FAIL;
    }
    uint32_t previous_job;
    bool busy, last_ok;
    get_state(&previous_job, &busy, &last_ok);
    if (busy) {
        httpd_resp_set_status(request, "409 Conflict");
        return httpd_resp_sendstr(request, "Frame is refreshing");
    }
    uint8_t *frame = heap_caps_malloc(FRAME_BYTES, MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT);
    if (frame == NULL) {
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "No frame memory");
        return ESP_FAIL;
    }
    size_t received = 0;
    unsigned timeouts = 0;
    while (received < FRAME_BYTES) {
        int n = httpd_req_recv(request, (char *)frame + received, FRAME_BYTES - received);
        if (n == HTTPD_SOCK_ERR_TIMEOUT && ++timeouts < 5) continue;
        if (n <= 0) {
            heap_caps_free(frame);
            httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Upload interrupted");
            return ESP_FAIL;
        }
        received += (size_t)n;
        timeouts = 0;
    }
    display_job_t *work = malloc(sizeof(*work));
    if (work == NULL) {
        heap_caps_free(frame);
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "No job memory");
        return ESP_FAIL;
    }
    if (!begin_job(&work->job)) {
        heap_caps_free(frame);
        free(work);
        httpd_resp_set_status(request, "409 Conflict");
        return httpd_resp_sendstr(request, "Frame is refreshing");
    }
    s_current_slot = -1;
    s_ble_until_ms = 0;
    work->frame = frame;
    if (xTaskCreate(display_worker, "lan_display", 8192, work, 5, NULL) != pdPASS) {
        finish_job(false, 3);
        heap_caps_free(frame);
        free(work);
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "Display task failed");
        return ESP_FAIL;
    }
    char body[64];
    snprintf(body, sizeof(body), "{\"accepted\":true,\"job\":%lu}",
             (unsigned long)work->job);
    httpd_resp_set_status(request, "202 Accepted");
    httpd_resp_set_type(request, "application/json; charset=utf-8");
    return httpd_resp_sendstr(request, body);
}

static esp_err_t photo_handler(httpd_req_t *request)
{
    char header[8];
    if (httpd_req_get_hdr_value_str(request, "X-Photo-Slot", header,
                                     sizeof(header)) != ESP_OK) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Missing photo slot");
        return ESP_FAIL;
    }
    char *end = NULL;
    long slot = strtol(header, &end, 10);
    if (*end != '\0' || slot < 0 || slot >= MAX_SLOTS ||
        request->content_len != FRAME_BYTES) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Invalid slot or frame length");
        return ESP_FAIL;
    }
    uint32_t job;
    if (!begin_job(&job)) {
        httpd_resp_set_status(request, "409 Conflict");
        return httpd_resp_sendstr(request, "Frame is busy");
    }
    if (!transfer_storage_begin()) {
        finish_job(false, 2);
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "Storage unavailable");
        return ESP_FAIL;
    }
    char final[32], temporary[32];
    slot_path((int)slot, final, sizeof(final));
    snprintf(temporary, sizeof(temporary), MSC_MOUNT_POINT "/F%02ld.TMP", slot);
    FILE *file = fopen(temporary, "wb");
    size_t remaining = FRAME_BYTES;
    bool ok = file != NULL;
    uint8_t chunk[4096];
    unsigned timeouts = 0;
    while (ok && remaining > 0) {
        size_t wanted = remaining < sizeof(chunk) ? remaining : sizeof(chunk);
        int n = httpd_req_recv(request, (char *)chunk, wanted);
        if (n == HTTPD_SOCK_ERR_TIMEOUT && ++timeouts < 5) continue;
        if (n <= 0 || fwrite(chunk, 1, n, file) != (size_t)n) {
            ok = false;
            break;
        }
        remaining -= (size_t)n;
        timeouts = 0;
    }
    if (file != NULL && fclose(file) != 0) ok = false;
    if (ok && remaining == 0) {
        remove(final);
        ok = rename(temporary, final) == 0;
    }
    if (!ok) remove(temporary);
    transfer_storage_end();
    finish_job(ok, ok ? 0 : 2);
    if (!ok) {
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR,
                            "Photo save failed; check available storage");
        return ESP_FAIL;
    }
    httpd_resp_set_type(request, "application/json");
    return httpd_resp_sendstr(request, "{\"saved\":true}");
}

static esp_err_t audio_upload_handler(httpd_req_t *request)
{
    char format_header[8];
    if (httpd_req_get_hdr_value_str(request, "X-Audio-Format", format_header,
                                     sizeof(format_header)) != ESP_OK) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Missing audio format");
        return ESP_FAIL;
    }
    uint8_t format = strcmp(format_header, "mp3") == 0 ? 1 :
                     strcmp(format_header, "wav") == 0 ? 2 : 0;
    if (format == 0 || request->content_len < 44 ||
        request->content_len > AUDIO_MAX_BYTES) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST,
                            "Expected MP3/WAV up to 12 MiB");
        return ESP_FAIL;
    }
    audio_player_status_t audio = audio_player_status();
    audio_player_control(0, audio.volume, audio.loop);
    for (int i = 0; i < 50 && audio_player_status().playing; i++)
        vTaskDelay(pdMS_TO_TICKS(100));
    if (audio_player_status().playing) {
        httpd_resp_set_status(request, "409 Conflict");
        return httpd_resp_sendstr(request, "Audio is still stopping");
    }
    uint32_t job;
    if (!begin_job(&job)) {
        httpd_resp_set_status(request, "409 Conflict");
        return httpd_resp_sendstr(request, "Frame is busy");
    }
    if (!transfer_storage_begin()) {
        finish_job(false, 2);
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "Storage unavailable");
        return ESP_FAIL;
    }
    const char *temporary = MSC_MOUNT_POINT "/MUSIC.TMP";
    const char *final = format == 1 ? AUDIO_MP3_PATH : AUDIO_WAV_PATH;
    const char *other = format == 1 ? AUDIO_WAV_PATH : AUDIO_MP3_PATH;
    FILE *file = fopen(temporary, "wb");
    size_t remaining = request->content_len;
    bool ok = file != NULL;
    uint8_t chunk[4096];
    unsigned timeouts = 0;
    while (ok && remaining > 0) {
        size_t wanted = remaining < sizeof(chunk) ? remaining : sizeof(chunk);
        int n = httpd_req_recv(request, (char *)chunk, wanted);
        if (n == HTTPD_SOCK_ERR_TIMEOUT && ++timeouts < 5) continue;
        if (n <= 0 || fwrite(chunk, 1, n, file) != (size_t)n) {
            ok = false;
            break;
        }
        remaining -= (size_t)n;
        timeouts = 0;
    }
    if (file != NULL && fclose(file) != 0) ok = false;
    if (ok && remaining == 0) {
        remove(final);
        ok = rename(temporary, final) == 0;
        if (ok) remove(other);
    }
    if (!ok) remove(temporary);
    transfer_storage_end();
    if (ok) audio_player_track_saved(format);
    finish_job(ok, ok ? 0 : 2);
    if (!ok) {
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR,
                            "Audio save failed; check free space");
        return ESP_FAIL;
    }
    httpd_resp_set_type(request, "application/json");
    return httpd_resp_sendstr(request, "{\"saved\":true}");
}

static esp_err_t audio_control_handler(httpd_req_t *request)
{
    uint8_t data[3];
    size_t read = 0;
    if (request->content_len == sizeof(data)) {
        while (read < sizeof(data)) {
            int n = httpd_req_recv(request, (char *)data + read, sizeof(data) - read);
            if (n <= 0) break;
            read += (size_t)n;
        }
    }
    if (read != sizeof(data) || data[0] > 4 || data[1] > 100 || data[2] > 1 ||
        !audio_player_control(data[0], data[1], data[2] != 0)) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Invalid audio control");
        return ESP_FAIL;
    }
    httpd_resp_set_type(request, "application/json");
    return httpd_resp_sendstr(request, "{\"ok\":true}");
}

static esp_err_t pomodoro_control_handler(httpd_req_t *request)
{
    uint8_t data[7];
    size_t read = 0;
    if (request->content_len == sizeof(data)) {
        while (read < sizeof(data)) {
            int n = httpd_req_recv(request, (char *)data + read, sizeof(data) - read);
            if (n <= 0) break;
            read += (size_t)n;
        }
    }
    if (read != sizeof(data) || !pomodoro_control(data[0],
            (uint16_t)(data[1] | (data[2] << 8)),
            (uint16_t)(data[3] | (data[4] << 8)), data[5], data[6])) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST,
                            "Invalid pomodoro settings");
        return ESP_FAIL;
    }
    httpd_resp_set_type(request, "application/json");
    return httpd_resp_sendstr(request, "{\"ok\":true}");
}

static esp_err_t plan_handler(httpd_req_t *request)
{
    uint8_t data[8];
    size_t received = 0;
    if (request->content_len == sizeof(data)) {
        while (received < sizeof(data)) {
            int n = httpd_req_recv(request, (char *)data + received,
                                   sizeof(data) - received);
            if (n <= 0) break;
            received += (size_t)n;
        }
    }
    if (received != sizeof(data)) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Expected 8 plan bytes");
        return ESP_FAIL;
    }
    saved_plan_t next = {
        .magic = PLAN_MAGIC,
        .count = data[0],
        .shuffle = data[1],
        .interval_seconds = (uint16_t)(data[2] | (data[3] << 8)),
        .start_hour = data[4],
        .end_hour = data[5],
        .enabled = data[6],
    };
    if (next.count > MAX_SLOTS || next.shuffle > 1 ||
        next.interval_seconds < 60 || next.start_hour > 23 ||
        next.end_hour > 23 || next.enabled > 1 || data[7] != 0 ||
        (next.enabled && next.count == 0)) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Invalid playback plan");
        return ESP_FAIL;
    }
    if (next.count > 0) {
        if (!transfer_storage_begin()) {
            httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "Storage unavailable");
            return ESP_FAIL;
        }
        bool all_present = true;
        for (int i = 0; i < next.count; i++) {
            char path[32];
            struct stat st;
            slot_path(i, path, sizeof(path));
            if (stat(path, &st) != 0 || st.st_size != FRAME_BYTES) {
                all_present = false;
                break;
            }
        }
        transfer_storage_end();
        if (!all_present) {
            httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Playback photo missing");
            return ESP_FAIL;
        }
    }
    saved_plan_t previous;
    portENTER_CRITICAL(&s_state_lock);
    previous = s_plan;
    s_plan = next;
    portEXIT_CRITICAL(&s_state_lock);
    if (!save_plan()) {
        portENTER_CRITICAL(&s_state_lock);
        s_plan = previous;
        portEXIT_CRITICAL(&s_state_lock);
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "Plan save failed");
        return ESP_FAIL;
    }
    s_next_index = 0;
    s_next_due_ms = esp_timer_get_time() / 1000 + 3000;
    s_next_requested = false;
    httpd_resp_set_type(request, "application/json");
    return httpd_resp_sendstr(request, "{\"saved\":true}");
}

static esp_err_t next_handler(httpd_req_t *request)
{
    if (!s_plan.enabled || s_plan.count == 0) {
        httpd_resp_send_err(request, HTTPD_400_BAD_REQUEST, "Playback is not enabled");
        return ESP_FAIL;
    }
    s_next_requested = true;
    httpd_resp_set_status(request, "202 Accepted");
    return httpd_resp_sendstr(request, "{\"accepted\":true}");
}

static esp_err_t storage_handler(httpd_req_t *request)
{
    if (!transfer_storage_begin()) {
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "Storage unavailable");
        return ESP_FAIL;
    }
    uint64_t total = 0, free_bytes = 0;
    esp_err_t err = esp_vfs_fat_info(MSC_MOUNT_POINT, &total, &free_bytes);
    bool sd = storage_msc_medium() == STORAGE_MEDIUM_SD;
    transfer_storage_end();
    if (err != ESP_OK) {
        httpd_resp_send_err(request, HTTPD_500_INTERNAL_SERVER_ERROR, "Storage info unavailable");
        return ESP_FAIL;
    }
    char body[160];
    snprintf(body, sizeof(body), "{\"total_bytes\":%llu,\"free_bytes\":%llu,\"sd\":%s}",
             (unsigned long long)total, (unsigned long long)free_bytes,
             sd ? "true" : "false");
    httpd_resp_set_type(request, "application/json");
    return httpd_resp_sendstr(request, body);
}

static bool within_hours(const saved_plan_t *plan)
{
    if (plan->start_hour == plan->end_hour) return true;
    time_t now = time(NULL);
    if (now < 1577836800) return false;
    struct tm local;
    localtime_r(&now, &local);
    int hour = local.tm_hour;
    if (plan->start_hour < plan->end_hour)
        return hour >= plan->start_hour && hour < plan->end_hour;
    return hour >= plan->start_hour || hour < plan->end_hour;
}

static void playlist_task(void *arg)
{
    (void)arg;
    s_next_due_ms = esp_timer_get_time() / 1000 + 30000;
    for (;;) {
        vTaskDelay(pdMS_TO_TICKS(1000));
        int64_t now = esp_timer_get_time() / 1000;
        if (s_ble_until_ms > 0) {
            if (now < s_ble_until_ms) continue;
            if (s_plan.enabled && s_plan.count > 0) {
                s_ble_until_ms = 0;
                if (s_resume_slot >= 0 && s_resume_slot < s_plan.count)
                    s_next_index = (uint8_t)s_resume_slot;
                s_next_requested = true;
            } else {
                uint32_t job;
                if (begin_job(&job)) {
                    s_ble_until_ms = 0;
                    uint8_t *white = heap_caps_malloc(FRAME_BYTES,
                        MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT);
                    bool cleared = false;
                    if (white != NULL) {
                        memset(white, 0x11, FRAME_BYTES);
                        cleared = transfer_display_bin(white, FRAME_BYTES);
                        heap_caps_free(white);
                    }
                    finish_job(cleared, cleared ? 0 : 3);
                }
            }
        }
        saved_plan_t plan;
        portENTER_CRITICAL(&s_state_lock);
        plan = s_plan;
        portEXIT_CRITICAL(&s_state_lock);
        if (!plan.enabled || plan.count == 0) continue;
        now = esp_timer_get_time() / 1000;
        bool requested = s_next_requested;
        if (!requested && (now < s_next_due_ms || !within_hours(&plan))) continue;
        uint32_t job;
        if (!begin_job(&job)) continue;
        s_next_requested = false;
        int slot = plan.shuffle ? (int)(esp_random() % plan.count) : s_next_index;
        if (plan.shuffle && plan.count > 1 && slot == s_current_slot)
            slot = (slot + 1) % plan.count;
        s_next_index = (uint8_t)((slot + 1) % plan.count);
        s_current_slot = slot;
        uint8_t *frame = heap_caps_malloc(FRAME_BYTES,
                                          MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT);
        bool ok = frame != NULL;
        if (ok) {
            ok = transfer_storage_begin();
            if (ok) {
                char path[32];
                slot_path(slot, path, sizeof(path));
                FILE *file = fopen(path, "rb");
                ok = file != NULL && fread(frame, 1, FRAME_BYTES, file) == FRAME_BYTES;
                if (file != NULL) fclose(file);
                transfer_storage_end();
            }
        }
        if (ok) {
            portENTER_CRITICAL(&s_state_lock);
            s_phase = 2;
            s_refresh_started_ms = esp_timer_get_time() / 1000;
            portEXIT_CRITICAL(&s_state_lock);
            ok = transfer_display_bin(frame, FRAME_BYTES);
        }
        if (frame != NULL) heap_caps_free(frame);
        finish_job(ok, ok ? 0 : s_phase == 2 ? 3 : 2);
        s_next_due_ms = esp_timer_get_time() / 1000 +
                        (int64_t)plan.interval_seconds * 1000;
    }
}

void network_api_playlist_start(void)
{
    load_plan();
    if (xTaskCreate(playlist_task, "playlist", 8192, NULL, 4, NULL) != pdPASS)
        ESP_LOGE(TAG, "playlist task failed");
}

void network_api_start(void)
{
    if (s_server != NULL) return;
    httpd_config_t config = HTTPD_DEFAULT_CONFIG();
    config.stack_size = 8192;
    config.max_uri_handlers = 16;
    config.recv_wait_timeout = 10;
    config.send_wait_timeout = 10;
    esp_err_t err = httpd_start(&s_server, &config);
    if (err != ESP_OK) {
        ESP_LOGE(TAG, "HTTP server start failed: %s", esp_err_to_name(err));
        return;
    }
    const httpd_uri_t status_uri = {
        .uri = "/api/status", .method = HTTP_GET, .handler = status_handler,
    };
    const httpd_uri_t frame_uri = {
        .uri = "/api/frame", .method = HTTP_GET, .handler = frame_handler,
    };
    const httpd_uri_t wifi_scan_uri = {
        .uri = "/api/wifi/scan", .method = HTTP_GET, .handler = wifi_scan_handler,
    };
    const httpd_uri_t wifi_connect_uri = {
        .uri = "/api/wifi/connect", .method = HTTP_POST,
        .handler = wifi_connect_handler,
    };
    const httpd_uri_t color_mode_uri = {
        .uri = "/api/color-mode", .method = HTTP_POST, .handler = color_mode_handler,
    };
    const httpd_uri_t display_uri = {
        .uri = "/api/display", .method = HTTP_POST, .handler = display_handler,
    };
    const httpd_uri_t photo_uri = {
        .uri = "/api/photo", .method = HTTP_POST, .handler = photo_handler,
    };
    const httpd_uri_t plan_uri = {
        .uri = "/api/plan", .method = HTTP_POST, .handler = plan_handler,
    };
    const httpd_uri_t next_uri = {
        .uri = "/api/next", .method = HTTP_POST, .handler = next_handler,
    };
    const httpd_uri_t storage_uri = {
        .uri = "/api/storage", .method = HTTP_GET, .handler = storage_handler,
    };
    const httpd_uri_t audio_uri = {
        .uri = "/api/audio", .method = HTTP_POST, .handler = audio_upload_handler,
    };
    const httpd_uri_t audio_control_uri = {
        .uri = "/api/audio/control", .method = HTTP_POST,
        .handler = audio_control_handler,
    };
    const httpd_uri_t pomodoro_control_uri = {
        .uri = "/api/pomodoro/control", .method = HTTP_POST,
        .handler = pomodoro_control_handler,
    };
    httpd_register_uri_handler(s_server, &status_uri);
    httpd_register_uri_handler(s_server, &frame_uri);
    httpd_register_uri_handler(s_server, &wifi_scan_uri);
    httpd_register_uri_handler(s_server, &wifi_connect_uri);
    httpd_register_uri_handler(s_server, &color_mode_uri);
    httpd_register_uri_handler(s_server, &display_uri);
    httpd_register_uri_handler(s_server, &photo_uri);
    httpd_register_uri_handler(s_server, &plan_uri);
    httpd_register_uri_handler(s_server, &next_uri);
    httpd_register_uri_handler(s_server, &storage_uri);
    httpd_register_uri_handler(s_server, &audio_uri);
    httpd_register_uri_handler(s_server, &audio_control_uri);
    httpd_register_uri_handler(s_server, &pomodoro_control_uri);
    if (!s_discovery_started && xTaskCreate(discovery_task, "discover", 3072,
                                             NULL, 4, NULL) == pdPASS)
        s_discovery_started = true;
    ESP_LOGI(TAG, "LAN manager API listening on port 80");
}
