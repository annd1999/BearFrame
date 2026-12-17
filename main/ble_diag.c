#include "ble_diag.h"
#include <string.h>
#include "esp_heap_caps.h"
#include "esp_hosted_misc.h"
#include "esp_log.h"
#include "host/ble_hs.h"
#include "host/ble_uuid.h"
#include "host/util/util.h"
#include "nimble/nimble_port.h"
#include "nimble/nimble_port_freertos.h"
#include "services/gap/ble_svc_gap.h"
#include "services/gatt/ble_svc_gatt.h"
#include "network_api.h"

void ble_store_config_init(void);
static const char *TAG = "ble-photo";
static uint8_t s_addr_type;
static uint8_t *s_jpeg;
static uint32_t s_expected, s_received;
static volatile uint8_t s_state;

/* d0a10b01-5e3c-4c2a-9f90-317ab80a0001 .. 0004 */
#define FRAME_UUID(n) BLE_UUID128_INIT(n,0x00,0x0a,0xb8,0x7a,0x31,0x90,0x9f,0x2a,0x4c,0x3c,0x5e,0x01,0x0b,0xa1,0xd0)
static const ble_uuid128_t svc_uuid = FRAME_UUID(1);
static const ble_uuid128_t ctrl_uuid = FRAME_UUID(2);
static const ble_uuid128_t data_uuid = FRAME_UUID(3);
static const ble_uuid128_t state_uuid = FRAME_UUID(4);

void ble_diag_transfer_result(bool success) { s_state = success ? 3 : 4; }

static int access_photo(uint16_t conn, uint16_t attr,
                        struct ble_gatt_access_ctxt *ctxt, void *arg)
{
    (void)conn; (void)attr; (void)arg;
    if (ble_uuid_cmp(ctxt->chr->uuid, &state_uuid.u) == 0)
        return os_mbuf_append(ctxt->om, (const void *)&s_state, 1) == 0 ?
            0 : BLE_ATT_ERR_INSUFFICIENT_RES;
    if (ctxt->op != BLE_GATT_ACCESS_OP_WRITE_CHR)
        return BLE_ATT_ERR_UNLIKELY;
    uint16_t length = OS_MBUF_PKTLEN(ctxt->om);
    if (ble_uuid_cmp(ctxt->chr->uuid, &ctrl_uuid.u) == 0) {
        uint8_t command[5];
        if (length != 5 || os_mbuf_copydata(ctxt->om, 0, 5, command) != 0)
            return BLE_ATT_ERR_INVALID_ATTR_VALUE_LEN;
        if (command[0] == 1) {
            uint32_t size = (uint32_t)command[1] | (uint32_t)command[2] << 8 |
                            (uint32_t)command[3] << 16 | (uint32_t)command[4] << 24;
            if (size < 100 || size > 1048576 || s_state == 2)
                return BLE_ATT_ERR_INVALID_ATTR_VALUE_LEN;
            if (s_jpeg != NULL) heap_caps_free(s_jpeg);
            s_jpeg = heap_caps_malloc(size, MALLOC_CAP_SPIRAM | MALLOC_CAP_8BIT);
            if (s_jpeg == NULL) { s_state = 4; return BLE_ATT_ERR_INSUFFICIENT_RES; }
            s_expected = size; s_received = 0; s_state = 1;
            return 0;
        }
        if (command[0] == 2 && s_state == 1 && s_received == s_expected) {
            if (s_jpeg[0] != 0xff || s_jpeg[1] != 0xd8 ||
                s_jpeg[s_expected - 2] != 0xff || s_jpeg[s_expected - 1] != 0xd9)
                return BLE_ATT_ERR_UNLIKELY;
            if (!network_api_temporary_photo(s_jpeg, s_expected)) {
                s_state = 5; return BLE_ATT_ERR_UNLIKELY;
            }
            s_jpeg = NULL; s_state = 2;
            return 0;
        }
        return BLE_ATT_ERR_UNLIKELY;
    }
    if (ble_uuid_cmp(ctxt->chr->uuid, &data_uuid.u) == 0) {
        if (s_state != 1 || s_jpeg == NULL || length == 0 ||
            length > s_expected - s_received)
            return BLE_ATT_ERR_INVALID_ATTR_VALUE_LEN;
        if (os_mbuf_copydata(ctxt->om, 0, length, s_jpeg + s_received) != 0)
            return BLE_ATT_ERR_UNLIKELY;
        s_received += length;
        return 0;
    }
    return BLE_ATT_ERR_UNLIKELY;
}

static const struct ble_gatt_svc_def services[] = {
    { .type = BLE_GATT_SVC_TYPE_PRIMARY, .uuid = &svc_uuid.u,
      .characteristics = (struct ble_gatt_chr_def[]) {
          { .uuid = &ctrl_uuid.u, .access_cb = access_photo,
            .flags = BLE_GATT_CHR_F_WRITE | BLE_GATT_CHR_F_WRITE_ENC },
          { .uuid = &data_uuid.u, .access_cb = access_photo,
            .flags = BLE_GATT_CHR_F_WRITE | BLE_GATT_CHR_F_WRITE_ENC },
          { .uuid = &state_uuid.u, .access_cb = access_photo,
            .flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_READ_ENC },
          { 0 }
      } },
    { 0 }
};

static void advertise(void);
static int gap_event(struct ble_gap_event *event, void *arg)
{
    (void)arg;
    if (event->type == BLE_GAP_EVENT_CONNECT) {
        if (event->connect.status != 0) advertise();
        else ESP_LOGI(TAG, "Android connected");
    } else if (event->type == BLE_GAP_EVENT_DISCONNECT) {
        if (s_state == 1 && s_jpeg != NULL) {
            heap_caps_free(s_jpeg); s_jpeg = NULL; s_state = 0;
        }
        advertise();
    } else if (event->type == BLE_GAP_EVENT_ADV_COMPLETE) advertise();
    return 0;
}
static void advertise(void)
{
    struct ble_hs_adv_fields fields = {0};
    fields.flags = BLE_HS_ADV_F_DISC_GEN | BLE_HS_ADV_F_BREDR_UNSUP;
    const char *name = ble_svc_gap_device_name();
    fields.name = (uint8_t *)name;
    fields.name_len = strlen(name);
    fields.name_is_complete = 1;
    if (ble_gap_adv_set_fields(&fields) != 0) return;
    struct ble_gap_adv_params params = {0};
    params.conn_mode = BLE_GAP_CONN_MODE_UND;
    params.disc_mode = BLE_GAP_DISC_MODE_GEN;
    int rc = ble_gap_adv_start(s_addr_type, NULL, BLE_HS_FOREVER,
                               &params, gap_event, NULL);
    ESP_LOGI(TAG, "BLE photo advertising: %d", rc);
}
static void on_reset(int reason) { ESP_LOGW(TAG, "BLE host reset: %d", reason); }
static void on_sync(void)
{
    if (ble_hs_util_ensure_addr(0) != 0 ||
        ble_hs_id_infer_auto(0, &s_addr_type) != 0) return;
    advertise();
}
static void host_task(void *arg)
{
    (void)arg;
    nimble_port_run();
    nimble_port_freertos_deinit();
}
void ble_diag_start(void)
{
    esp_err_t err = esp_hosted_bt_controller_init();
    if (err != ESP_OK) { ESP_LOGE(TAG, "BT init: %s", esp_err_to_name(err)); return; }
    err = esp_hosted_bt_controller_enable();
    if (err != ESP_OK) { ESP_LOGE(TAG, "BT enable: %s", esp_err_to_name(err)); return; }
    err = nimble_port_init();
    if (err != ESP_OK) { ESP_LOGE(TAG, "NimBLE init: %s", esp_err_to_name(err)); return; }
    ble_hs_cfg.reset_cb = on_reset;
    ble_hs_cfg.sync_cb = on_sync;
    ble_hs_cfg.sm_io_cap = BLE_HS_IO_NO_INPUT_OUTPUT;
    ble_hs_cfg.sm_bonding = 1;
    /* ESP-Hosted C5 SC pairing fails DHKey verification with some Android
     * controllers. Legacy LE bonding is sufficient for encrypted transfers. */
    ble_hs_cfg.sm_sc = 0;
    ble_hs_cfg.sm_our_key_dist = BLE_SM_PAIR_KEY_DIST_ENC | BLE_SM_PAIR_KEY_DIST_ID;
    ble_hs_cfg.sm_their_key_dist = BLE_SM_PAIR_KEY_DIST_ENC | BLE_SM_PAIR_KEY_DIST_ID;
    ble_svc_gap_init();
    ble_svc_gatt_init();
    ble_svc_gap_device_name_set("XiaoXiongFrame");
    ble_store_config_init();
    int rc = ble_gatts_count_cfg(services);
    if (rc == 0) rc = ble_gatts_add_svcs(services);
    if (rc != 0) { ESP_LOGE(TAG, "GATT setup: %d", rc); return; }
    nimble_port_freertos_init(host_task);
}
