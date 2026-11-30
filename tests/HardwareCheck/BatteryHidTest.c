#include "../../firmware/battery/battery_hid.h"

#include <assert.h>
#include <string.h>

static void expect_report(const battery_hid_state *state, uint64_t now, uint8_t value)
{
    uint8_t report[BATTERY_HID_REPORT_SIZE];
    assert(battery_hid_get_feature(state, BATTERY_HID_REPORT_ID, now, report, sizeof report)
        == BATTERY_HID_REPORT_SIZE);
    assert(report[0] == BATTERY_HID_REPORT_ID);
    assert(report[1] == value);
}

int main(void)
{
    const uint8_t descriptor[] = {
        0x05, 0x06, 0x09, 0x01, 0xa1, 0x01, 0x85, 0x01, 0x09, 0x20,
        0x15, 0, 0x25, 100, 0x75, 8, 0x95, 1, 0xb1, 0x42, 0xc0
    };
    assert(battery_hid_descriptor_size == sizeof descriptor);
    assert(memcmp(battery_hid_descriptor, descriptor, sizeof descriptor) == 0);

    battery_hid_state state = {0};
    uint8_t report[BATTERY_HID_REPORT_SIZE] = {0x5a, 0x5a};
    assert(battery_hid_get_feature(&state, 2, 0, report, sizeof report) == 0);
    assert(battery_hid_get_feature(&state, BATTERY_HID_REPORT_ID, 0, report, 1) == 0);
    assert(report[0] == 0x5a && report[1] == 0x5a);
    expect_report(&state, 0, BATTERY_HID_UNKNOWN);
    battery_hid_update(&state, 67, 1);
    expect_report(&state, 1, BATTERY_HID_UNKNOWN);

    battery_hid_set_link(&state, true);
    expect_report(&state, 2, BATTERY_HID_UNKNOWN);
    battery_hid_update(&state, 0, 3);
    expect_report(&state, 3, 0);
    battery_hid_update(&state, 100, 4);
    expect_report(&state, 4, 100);
    battery_hid_update(&state, 67, 5);
    battery_hid_set_link(&state, true);
    expect_report(&state, 4, BATTERY_HID_UNKNOWN);
    expect_report(&state, 5 + BATTERY_HID_MAX_AGE_MS - 1, 67);
    expect_report(&state, 5 + BATTERY_HID_MAX_AGE_MS, BATTERY_HID_UNKNOWN);

    battery_hid_update(&state, 101, 20);
    expect_report(&state, 20, BATTERY_HID_UNKNOWN);
    battery_hid_update(&state, 33, 21);
    expect_report(&state, 21, 33);
    battery_hid_set_link(&state, false);
    expect_report(&state, 22, BATTERY_HID_UNKNOWN);
    battery_hid_set_link(&state, true);
    expect_report(&state, 23, BATTERY_HID_UNKNOWN);
    battery_hid_update(&state, 55, 24);
    expect_report(&state, 24, 55);
}
