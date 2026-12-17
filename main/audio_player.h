#pragma once

#include <stdbool.h>
#include <stdint.h>

#define AUDIO_MAX_BYTES (12 * 1024 * 1024)
#define AUDIO_MP3_PATH "/msc/MUSIC.MP3"
#define AUDIO_WAV_PATH "/msc/MUSIC.WAV"

typedef struct {
    bool ready;
    bool available;
    bool playing;
    bool paused;
    bool loop;
    uint8_t volume;
    uint8_t format; /* 1 = MP3, 2 = WAV */
    int error;
    uint32_t position_seconds;
} audio_player_status_t;

void audio_player_start(void);
audio_player_status_t audio_player_status(void);
bool audio_player_control(uint8_t action, uint8_t volume, bool loop);
void audio_player_track_saved(uint8_t format);

typedef struct {
    bool running;
    bool paused;
    bool resting;
    uint8_t cycles_done;
    uint8_t cycles;
    uint16_t focus_minutes;
    uint16_t rest_minutes;
    uint8_t volume;
    uint32_t remaining_seconds;
} pomodoro_status_t;

pomodoro_status_t pomodoro_status(void);
bool pomodoro_control(uint8_t action, uint16_t focus_minutes,
                      uint16_t rest_minutes, uint8_t cycles, uint8_t volume);
