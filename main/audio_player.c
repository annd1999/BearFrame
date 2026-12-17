#include "audio_player.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>

#include "driver/i2c_master.h"
#include "driver/i2s_std.h"
#include "esp_audio_dec_default.h"
#include "esp_audio_simple_dec.h"
#include "esp_audio_simple_dec_default.h"
#include "esp_codec_dev.h"
#include "esp_codec_dev_defaults.h"
#include "esp_heap_caps.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "nvs.h"
#include "transfer.h"

#define AUDIO_MAGIC 0x41554431u
#define AUDIO_STACK 12288

typedef struct {
    uint32_t magic;
    uint8_t format;
    uint8_t enabled;
    uint8_t loop;
    uint8_t volume;
} saved_audio_t;

static const char *TAG = "audio-player";
static saved_audio_t s_saved = { .magic = AUDIO_MAGIC, .volume = 35 };
static volatile bool s_ready;
static volatile bool s_playing;
static volatile bool s_paused;
static volatile int s_error;
static volatile uint32_t s_position;
static volatile bool s_restart;
static i2s_chan_handle_t s_tx;
static esp_codec_dev_handle_t s_codec;
static bool s_codec_open;
static uint32_t s_rate;
static volatile bool s_beep_pending;
static struct {
    uint16_t focus_minutes;
    uint16_t rest_minutes;
    uint8_t cycles;
    uint8_t volume;
    volatile bool running;
    volatile bool paused;
    volatile bool resting;
    volatile uint8_t cycles_done;
    volatile int64_t due_us;
    volatile uint32_t paused_seconds;
} s_pomo = { .focus_minutes = 25, .rest_minutes = 5,
             .cycles = 4, .volume = 45 };

typedef struct {
    uint16_t focus_minutes;
    uint16_t rest_minutes;
    uint8_t cycles;
    uint8_t volume;
} saved_pomo_t;

static void save_pomodoro(void)
{
    nvs_handle_t h;
    if (nvs_open("pomodoro", NVS_READWRITE, &h) != ESP_OK) return;
    saved_pomo_t value = { s_pomo.focus_minutes, s_pomo.rest_minutes,
                           s_pomo.cycles, s_pomo.volume };
    nvs_set_blob(h, "settings", &value, sizeof(value));
    nvs_commit(h);
    nvs_close(h);
}

static void load_pomodoro(void)
{
    nvs_handle_t h;
    if (nvs_open("pomodoro", NVS_READONLY, &h) != ESP_OK) return;
    saved_pomo_t value;
    size_t length = sizeof(value);
    esp_err_t err = nvs_get_blob(h, "settings", &value, &length);
    nvs_close(h);
    if (err != ESP_OK || length != sizeof(value) ||
        value.focus_minutes < 1 || value.focus_minutes > 180 ||
        value.rest_minutes < 1 || value.rest_minutes > 60 ||
        value.cycles > 12 || value.volume > 100) return;
    s_pomo.focus_minutes = value.focus_minutes;
    s_pomo.rest_minutes = value.rest_minutes;
    s_pomo.cycles = value.cycles;
    s_pomo.volume = value.volume;
}

pomodoro_status_t pomodoro_status(void)
{
    uint32_t remaining = 0;
    if (s_pomo.running) {
        if (s_pomo.paused) remaining = s_pomo.paused_seconds;
        else {
            int64_t delta = s_pomo.due_us - esp_timer_get_time();
            remaining = delta > 0 ? (uint32_t)((delta + 999999) / 1000000) : 0;
        }
    }
    return (pomodoro_status_t) {
        .running = s_pomo.running, .paused = s_pomo.paused,
        .resting = s_pomo.resting, .cycles_done = s_pomo.cycles_done,
        .cycles = s_pomo.cycles, .focus_minutes = s_pomo.focus_minutes,
        .rest_minutes = s_pomo.rest_minutes, .volume = s_pomo.volume,
        .remaining_seconds = remaining,
    };
}

bool pomodoro_control(uint8_t action, uint16_t focus_minutes,
                      uint16_t rest_minutes, uint8_t cycles, uint8_t volume)
{
    if (action > 5 || focus_minutes < 1 || focus_minutes > 180 ||
        rest_minutes < 1 || rest_minutes > 60 || cycles > 12 || volume > 100)
        return false;
    s_pomo.focus_minutes = focus_minutes;
    s_pomo.rest_minutes = rest_minutes;
    s_pomo.cycles = cycles;
    s_pomo.volume = volume;
    save_pomodoro();
    if (action == 0) {
        s_pomo.running = false;
        s_pomo.paused = false;
        s_beep_pending = false;
    } else if (action == 1) {
        s_pomo.running = false;
        s_pomo.paused = false;
        s_pomo.resting = false;
        s_pomo.cycles_done = 0;
        s_pomo.due_us = esp_timer_get_time() +
                        (int64_t)focus_minutes * 60000000;
        s_beep_pending = false;
        s_pomo.running = true;
    } else if (action == 2 && s_pomo.running && !s_pomo.paused) {
        s_pomo.paused_seconds = pomodoro_status().remaining_seconds;
        s_pomo.paused = true;
    } else if (action == 3 && s_pomo.running && s_pomo.paused) {
        s_pomo.due_us = esp_timer_get_time() +
                        (int64_t)s_pomo.paused_seconds * 1000000;
        s_pomo.paused = false;
    } else if (action == 5) {
        s_beep_pending = true;
    }
    return true;
}

static void pomodoro_tick(void)
{
    if (!s_pomo.running || s_pomo.paused ||
        esp_timer_get_time() < s_pomo.due_us) return;
    int64_t now = esp_timer_get_time();
    s_beep_pending = true;
    if (!s_pomo.resting) {
        s_pomo.cycles_done++;
        s_pomo.resting = true;
        s_pomo.due_us = now + (int64_t)s_pomo.rest_minutes * 60000000;
        ESP_LOGI(TAG, "Focus finished; take a break (%u/%u)",
                 s_pomo.cycles_done, s_pomo.cycles);
    } else if (s_pomo.cycles != 0 && s_pomo.cycles_done >= s_pomo.cycles) {
        s_pomo.running = false;
        ESP_LOGI(TAG, "Pomodoro complete");
    } else {
        s_pomo.resting = false;
        s_pomo.due_us = now + (int64_t)s_pomo.focus_minutes * 60000000;
        ESP_LOGI(TAG, "Break finished; focus again");
    }
}

static const char *track_path(uint8_t format)
{
    return format == 1 ? AUDIO_MP3_PATH : AUDIO_WAV_PATH;
}

static void save_settings(void)
{
    nvs_handle_t h;
    if (nvs_open("audio", NVS_READWRITE, &h) != ESP_OK) return;
    nvs_set_blob(h, "settings", &s_saved, sizeof(s_saved));
    nvs_commit(h);
    nvs_close(h);
}

static void load_settings(void)
{
    nvs_handle_t h;
    size_t size = sizeof(s_saved);
    if (nvs_open("audio", NVS_READONLY, &h) != ESP_OK) return;
    saved_audio_t value;
    esp_err_t err = nvs_get_blob(h, "settings", &value, &size);
    nvs_close(h);
    if (err == ESP_OK && size == sizeof(value) && value.magic == AUDIO_MAGIC &&
        value.format <= 2 && value.volume <= 100 && value.loop <= 1 &&
        value.enabled <= 1) s_saved = value;
}

audio_player_status_t audio_player_status(void)
{
    return (audio_player_status_t) {
        .ready = s_ready,
        .available = s_saved.format != 0,
        .playing = s_playing,
        .paused = s_paused,
        .loop = s_saved.loop != 0,
        .volume = s_saved.volume,
        .format = s_saved.format,
        .error = s_error,
        .position_seconds = s_position,
    };
}

bool audio_player_control(uint8_t action, uint8_t volume, bool loop)
{
    if (action > 4 || volume > 100) return false;
    if ((action == 1 || action == 3) && s_saved.format == 0) return false;
    s_saved.volume = volume;
    s_saved.loop = loop ? 1 : 0;
    if (action == 0) {
        s_saved.enabled = 0;
        s_paused = false;
    } else if (action == 1) {
        s_saved.enabled = 1;
        s_paused = false;
        s_restart = true;
        s_position = 0;
        s_error = 0;
    } else if (action == 2) {
        s_paused = true;
    } else if (action == 3) {
        s_saved.enabled = 1;
        s_paused = false;
    }
    save_settings();
    return true;
}

void audio_player_track_saved(uint8_t format)
{
    s_saved.format = format;
    s_saved.enabled = 0;
    s_paused = false;
    s_error = 0;
    s_position = 0;
    save_settings();
}

static bool audio_hardware_init(void)
{
    i2s_chan_config_t chan = I2S_CHANNEL_DEFAULT_CONFIG(I2S_NUM_0, I2S_ROLE_MASTER);
    chan.auto_clear = true;
    if (i2s_new_channel(&chan, &s_tx, NULL) != ESP_OK) return false;
    i2s_std_config_t std = {
        .clk_cfg = I2S_STD_CLK_DEFAULT_CONFIG(44100),
        .slot_cfg = I2S_STD_PHILIPS_SLOT_DEFAULT_CONFIG(I2S_DATA_BIT_WIDTH_16BIT,
                                                       I2S_SLOT_MODE_STEREO),
        .gpio_cfg = {
            .mclk = GPIO_NUM_13,
            .bclk = GPIO_NUM_12,
            .ws = GPIO_NUM_10,
            .dout = GPIO_NUM_9,
            .din = I2S_GPIO_UNUSED,
        },
    };
    if (i2s_channel_init_std_mode(s_tx, &std) != ESP_OK ||
        i2s_channel_enable(s_tx) != ESP_OK) return false;

    i2c_master_bus_config_t bus_cfg = {
        .i2c_port = I2C_NUM_0,
        .sda_io_num = GPIO_NUM_7,
        .scl_io_num = GPIO_NUM_8,
        .clk_source = I2C_CLK_SRC_DEFAULT,
        .glitch_ignore_cnt = 7,
        .flags.enable_internal_pullup = true,
    };
    i2c_master_bus_handle_t bus;
    if (i2c_new_master_bus(&bus_cfg, &bus) != ESP_OK) return false;
    audio_codec_i2c_cfg_t i2c_cfg = {
        .port = I2C_NUM_0,
        .addr = ES8311_CODEC_DEFAULT_ADDR,
        .bus_handle = bus,
    };
    const audio_codec_ctrl_if_t *ctrl = audio_codec_new_i2c_ctrl(&i2c_cfg);
    audio_codec_i2s_cfg_t i2s_cfg = { .port = I2S_NUM_0, .tx_handle = s_tx };
    const audio_codec_data_if_t *data = audio_codec_new_i2s_data(&i2s_cfg);
    const audio_codec_gpio_if_t *gpio = audio_codec_new_gpio();
    if (!ctrl || !data || !gpio) return false;
    es8311_codec_cfg_t codec_cfg = {
        .ctrl_if = ctrl,
        .gpio_if = gpio,
        .codec_mode = ESP_CODEC_DEV_WORK_MODE_DAC,
        .master_mode = false,
        .use_mclk = true,
        .pa_pin = GPIO_NUM_53,
        .pa_reverted = false,
        .hw_gain = { .pa_voltage = 5.0, .codec_dac_voltage = 3.3 },
        .mclk_div = 256,
    };
    const audio_codec_if_t *codec_if = es8311_codec_new(&codec_cfg);
    if (!codec_if) return false;
    esp_codec_dev_cfg_t dev_cfg = {
        .dev_type = ESP_CODEC_DEV_TYPE_OUT,
        .codec_if = codec_if,
        .data_if = data,
    };
    s_codec = esp_codec_dev_new(&dev_cfg);
    return s_codec != NULL;
}

static bool configure_output(uint32_t rate)
{
    if (rate < 8000 || rate > 48000) return false;
    if (s_codec_open && s_rate == rate) return true;
    if (s_codec_open) {
        esp_codec_dev_close(s_codec);
        s_codec_open = false;
    }
    if (s_rate != rate) {
        if (i2s_channel_disable(s_tx) != ESP_OK) return false;
        i2s_std_clk_config_t clk = I2S_STD_CLK_DEFAULT_CONFIG(rate);
        if (i2s_channel_reconfig_std_clock(s_tx, &clk) != ESP_OK ||
            i2s_channel_enable(s_tx) != ESP_OK) return false;
    }
    esp_codec_dev_sample_info_t sample = {
        .bits_per_sample = 16,
        .channel = 2,
        .channel_mask = 0x03,
        .sample_rate = rate,
    };
    if (esp_codec_dev_open(s_codec, &sample) != ESP_CODEC_DEV_OK) return false;
    s_codec_open = true;
    s_rate = rate;
    return esp_codec_dev_set_out_vol(s_codec, s_saved.volume) == ESP_CODEC_DEV_OK;
}

static uint8_t *load_track(uint8_t format, size_t *length)
{
    *length = 0;
    if (!transfer_storage_begin()) return NULL;
    const char *path = track_path(format);
    struct stat st;
    uint8_t *data = NULL;
    if (stat(path, &st) == 0 && st.st_size > 0 && st.st_size <= AUDIO_MAX_BYTES) {
        data = heap_caps_malloc(st.st_size, MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT);
        if (data != NULL) {
            FILE *file = fopen(path, "rb");
            if (file != NULL) {
                *length = fread(data, 1, st.st_size, file);
                fclose(file);
            }
            if (*length != (size_t)st.st_size) {
                heap_caps_free(data);
                data = NULL;
                *length = 0;
            }
        }
    }
    transfer_storage_end();
    return data;
}

static bool write_pcm(const uint8_t *pcm, uint32_t size,
                      const esp_audio_simple_dec_info_t *info,
                      uint8_t **stereo, size_t *stereo_size)
{
    if (info->bits_per_sample != 16 || info->channel < 1 || info->channel > 2 ||
        size % (info->channel * 2) != 0 || !configure_output(info->sample_rate)) {
        s_error = 5;
        return false;
    }
    if (info->channel == 1) {
        size_t needed = size * 2;
        if (needed > *stereo_size) {
            uint8_t *next = realloc(*stereo, needed);
            if (!next) { s_error = 2; return false; }
            *stereo = next;
            *stereo_size = needed;
        }
        const int16_t *input = (const int16_t *)pcm;
        int16_t *output = (int16_t *)*stereo;
        for (size_t i = 0; i < size / 2; i++) {
            output[i * 2] = input[i];
            output[i * 2 + 1] = input[i];
        }
        pcm = *stereo;
        size = needed;
    }
    if (esp_codec_dev_write(s_codec, (void *)pcm, size) != ESP_CODEC_DEV_OK) {
        s_error = 3;
        return false;
    }
    return true;
}

extern const uint8_t _binary_pomodoro_guitar_mp3_start[] asm("_binary_pomodoro_guitar_mp3_start");
extern const uint8_t _binary_pomodoro_guitar_mp3_end[] asm("_binary_pomodoro_guitar_mp3_end");

static bool play_track(uint8_t format, bool cue)
{
    size_t length = cue ?
        (size_t)(_binary_pomodoro_guitar_mp3_end -
                 _binary_pomodoro_guitar_mp3_start) : 0;
    uint8_t *track = cue ? (uint8_t *)_binary_pomodoro_guitar_mp3_start :
        load_track(format, &length);
    if (track == NULL) { s_error = 1; return false; }
    esp_audio_simple_dec_cfg_t cfg = {
        .dec_type = format == 1 ? ESP_AUDIO_SIMPLE_DEC_TYPE_MP3 :
                                  ESP_AUDIO_SIMPLE_DEC_TYPE_WAV,
        .use_frame_dec = false,
    };
    esp_audio_simple_dec_handle_t decoder = NULL;
    if (esp_audio_simple_dec_open(&cfg, &decoder) != ESP_AUDIO_ERR_OK) {
        if (!cue) heap_caps_free(track);
        s_error = 4;
        return false;
    }
    uint8_t *output = malloc(16384);
    uint8_t *stereo = NULL;
    size_t stereo_size = 0;
    uint32_t output_size = 16384;
    bool ok = output != NULL;
    uint64_t total_samples = 0;
    if (!ok) s_error = 2;
    esp_audio_simple_dec_raw_t raw = {
        .buffer = track,
        .len = length,
        .eos = true,
    };
    int stalled = 0;
    while (ok && raw.len > 0 && (cue || s_saved.enabled) && !s_restart) {
        if (!cue) pomodoro_tick();
        if (!cue && s_beep_pending) break;
        while (!cue && s_paused && s_saved.enabled && !s_restart && !s_beep_pending) {
            pomodoro_tick();
            vTaskDelay(pdMS_TO_TICKS(100));
        }
        if ((!cue && !s_saved.enabled) || s_restart || (!cue && s_beep_pending)) break;
            esp_audio_simple_dec_out_t frame = {
                .buffer = output,
                .len = output_size,
            };
            raw.consumed = 0;
            esp_audio_err_t err = esp_audio_simple_dec_process(decoder, &raw, &frame);
            if (err == ESP_AUDIO_ERR_BUFF_NOT_ENOUGH) {
                if (frame.needed_size <= output_size || frame.needed_size > 262144) {
                    s_error = 4; ok = false; break;
                }
                uint8_t *larger = realloc(output, frame.needed_size);
                if (!larger) { s_error = 2; ok = false; break; }
                output = larger;
                output_size = frame.needed_size;
                continue;
            }
            if (err != ESP_AUDIO_ERR_OK) { s_error = 4; ok = false; break; }
            if (frame.decoded_size > 0) {
                esp_audio_simple_dec_info_t info = {0};
                if (esp_audio_simple_dec_get_info(decoder, &info) != ESP_AUDIO_ERR_OK ||
                    !write_pcm(output, frame.decoded_size, &info,
                               &stereo, &stereo_size)) {
                    ok = false; break;
                }
                total_samples += frame.decoded_size / (info.channel * 2);
                s_position = total_samples / info.sample_rate;
                esp_codec_dev_set_out_vol(s_codec, cue ? s_pomo.volume : s_saved.volume);
            }
            if (raw.consumed > raw.len) { s_error = 4; ok = false; break; }
            if (raw.consumed == 0 && frame.decoded_size == 0 && ++stalled > 20) {
                s_error = 4; ok = false; break;
            }
            if (raw.consumed > 0 || frame.decoded_size > 0) stalled = 0;
            raw.len -= raw.consumed;
            raw.buffer += raw.consumed;
    }
    if (s_codec_open) {
        esp_codec_dev_close(s_codec);
        s_codec_open = false;
    }
    free(stereo);
    free(output);
    esp_audio_simple_dec_close(decoder);
    if (!cue) heap_caps_free(track);
    return ok;
}

static void audio_task(void *argument)
{
    (void)argument;
    if (!audio_hardware_init()) {
        ESP_LOGE(TAG, "ES8311/I2S initialization failed");
        s_error = 3;
        vTaskDelete(NULL);
        return;
    }
    if (esp_audio_dec_register_default() != ESP_AUDIO_ERR_OK ||
        esp_audio_simple_dec_register_default() != ESP_AUDIO_ERR_OK) {
        ESP_LOGE(TAG, "MP3/WAV decoder registration failed");
        s_error = 4;
        vTaskDelete(NULL);
        return;
    }
    s_ready = true;
    ESP_LOGI(TAG, "ES8311 speaker ready (J9, GPIO53 amplifier enable)");
    for (;;) {
        pomodoro_tick();
        if (s_beep_pending) {
            s_beep_pending = false;
            bool cue_ok = play_track(1, true);
            ESP_LOGI(TAG, "Pomodoro guitar preview %s (error=%d)",
                     cue_ok ? "done" : "failed", s_error);
            continue;
        }
        if (!s_saved.enabled || s_saved.format == 0) {
            vTaskDelay(pdMS_TO_TICKS(100));
            continue;
        }
        s_restart = false;
        s_position = 0;
        s_playing = true;
        bool ok = play_track(s_saved.format, false);
        s_playing = false;
        if (!ok) ESP_LOGE(TAG, "audio playback failed: %d", s_error);
        if (!s_restart && !s_beep_pending && (!s_saved.loop || !ok)) {
            s_saved.enabled = 0;
            save_settings();
        }
        vTaskDelay(pdMS_TO_TICKS(100));
    }
}

void audio_player_start(void)
{
    load_settings();
    load_pomodoro();
    if (xTaskCreate(audio_task, "audio", AUDIO_STACK, NULL, 4, NULL) != pdPASS)
        ESP_LOGE(TAG, "audio task creation failed");
}
