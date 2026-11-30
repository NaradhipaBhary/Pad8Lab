#ifndef PAD8LAB_BATTERY_HID_H
#define PAD8LAB_BATTERY_HID_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/* Reference descriptor for a dedicated HID interface. The radio and USB
 * adapters must serialize state access and use the same monotonic clock. */
enum {
    BATTERY_HID_REPORT_ID = 1,
    BATTERY_HID_REPORT_SIZE = 2,
    BATTERY_HID_UNKNOWN = 0xff,
    BATTERY_HID_MAX_AGE_MS = 120000
};

typedef struct {
    uint64_t updated_ms;
    uint8_t percentage;
    bool connected;
    bool valid;
} battery_hid_state;

extern const uint8_t battery_hid_descriptor[];
extern const size_t battery_hid_descriptor_size;

/* Initialize the state to zero and signal link loss before accepting new samples. */
void battery_hid_set_link(battery_hid_state *state, bool connected);

/* Call after RF validation and association to the current controller. */
void battery_hid_update(battery_hid_state *state, uint8_t percentage, uint64_t now_ms);

/* Returns zero for a request the USB adapter should not route here.
 * The adapter must only dispatch interface-scoped GET_REPORT(Feature) requests. */
size_t battery_hid_get_feature(const battery_hid_state *state, uint8_t report_id,
    uint64_t now_ms, uint8_t *report, size_t report_size);

#endif
