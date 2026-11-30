#include "battery_hid.h"

const uint8_t battery_hid_descriptor[] = {
    0x05, 0x06,                         /* Generic Device Controls */
    0x09, 0x01,                         /* Background/Nonuser Controls */
    0xa1, 0x01,                         /* Application collection */
    0x85, BATTERY_HID_REPORT_ID,
    0x09, 0x20,                         /* Battery Strength */
    0x15, 0x00,                         /* Logical minimum: 0% */
    0x25, 0x64,                         /* Logical maximum: 100% */
    0x75, 0x08,
    0x95, 0x01,
    0xb1, 0x42,                         /* Feature: data, variable, absolute, null state */
    0xc0
};

const size_t battery_hid_descriptor_size = sizeof battery_hid_descriptor;

void battery_hid_set_link(battery_hid_state *state, bool connected)
{
    if (state->connected != connected)
        state->valid = false;
    state->connected = connected;
}

void battery_hid_update(battery_hid_state *state, uint8_t percentage, uint64_t now_ms)
{
    state->valid = state->connected && percentage <= 100;
    if (state->valid) {
        state->percentage = percentage;
        state->updated_ms = now_ms;
    }
}

size_t battery_hid_get_feature(const battery_hid_state *state, uint8_t report_id,
    uint64_t now_ms, uint8_t *report, size_t report_size)
{
    if (report_id != BATTERY_HID_REPORT_ID || report_size < BATTERY_HID_REPORT_SIZE)
        return 0;

    const bool fresh = state->connected && state->valid && now_ms >= state->updated_ms &&
        now_ms - state->updated_ms < BATTERY_HID_MAX_AGE_MS;
    report[0] = BATTERY_HID_REPORT_ID;
    report[1] = fresh ? state->percentage : BATTERY_HID_UNKNOWN;
    return BATTERY_HID_REPORT_SIZE;
}
