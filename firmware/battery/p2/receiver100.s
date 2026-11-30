/* Receiver 1.00, application mapped at 0x6000. */
.section .radio_receive_hook, "ax"
    tjl radio_receive

.section .disconnect_hook, "ax"
    tjl disconnect

.section .feature_hook, "ax"
    tjl get_feature

.section .receiver_radio_code, "ax"
.global radio_receive, disconnect, get_feature
.thumb_func
radio_receive:
    /* Stock RX already validated hardware CRC and the 18-byte input checksum.
       r4 points to the DMA header. Set EQ to reuse both stock tail stores. */
    tloadrb r3, [r4, #5]
    tcmp r3, #0x8e
    tjeq check_length
    tcmp r3, #0x90
    tjeq check_length
    tcmp r3, #0x8d
    tjne clear_sample
check_length:
    tloadrb r3, [r4, #4]
    tmovs r2, #0x3f
    tand r3, r2
    tcmp r3, #22
    tjne clear_sample
    tloadrb r3, [r4, #0]
    tcmp r3, #23
    tjcc clear_sample
    tcmp r2, r2
    tjex lr
clear_sample:
    tloadr r3, battery_percent
    tmovs r2, #0
    tstorerb r2, [r3, #0]
    tcmp r2, #1
    tjex lr

.thumb_func
disconnect:
    /* r4 is zero on this stock link-loss path. Replay the displaced store. */
    tloadr r3, link_reset_flag
    tstorerb r4, [r3, #0]
    tloadr r3, battery_percent
    tstorerb r4, [r3, #0]
    tjex lr

.balign 4
battery_percent: .word 0x842e1c
link_reset_flag: .word 0x842e28

.section .receiver_usb_code, "ax"
.thumb_func
get_feature:
    /* Stock dispatcher passes phase in r0, setup in r4, request in r5 and
       wLength in r6. Its 0xa1 branch is the only caller of this hook. */
    tpush {lr}
    tcmp r5, #1
    tjne other_request
    tloadrh r3, [r4, #2]
    tloadr r2, feature_value
    tcmp r3, r2
    tjne other_request
    tloadrh r3, [r4, #4]
    tcmp r3, #2
    tjne other_request
    tloadr r3, usb_mode
    tloadrb r3, [r3, #0]
    tcmp r3, #0
    tjne other_request
    tcmp r0, #0
    tjne send_packet

    /* The stock estimator returns 1..100. Zero is the empty cache state. */
    tloadr r3, usb_battery_percent
    tloadrb r3, [r3, #0]
    tcmp r3, #1
    tjcc unknown
    tcmp r3, #100
    tjls prepare
unknown:
    tmovs r3, #0xff
prepare:
    tsub sp, #4
    tmov r0, sp
    tmovs r2, #1
    tstorerb r2, [r0, #0]
    tstorerb r3, [r0, #1]
    tloadr r3, ep0_source
    tstorer r0, [r3, #0]
    tmovs r2, #2
    tcmp r6, #2
    tjcs set_length
    tmov r2, r6
set_length:
    tloadr r3, ep0_remaining
    tstorerh r2, [r3, #0]
    /* Stock 0x8418 copies up to eight bytes to the FIFO synchronously. */
    tjl send_ep0
    tloadr r3, ep0_source
    tmovs r2, #0
    tstorer r2, [r3, #0]
    tadd sp, #4
    tpop {pc}
send_packet:
    tjl send_ep0
    tpop {pc}
other_request:
    tjl hid_class_in
    tpop {pc}
send_ep0:
    tloadr r3, stock_ep0_send
    tjex r3
hid_class_in:
    tloadr r3, stock_hid_class_in
    tjex r3

.balign 4
usb_battery_percent: .word 0x842e1c
feature_value:       .word 0x0301
usb_mode:            .word 0x842c54
ep0_source:          .word 0x842df0
ep0_remaining:       .word 0x842dea
stock_ep0_send:       .word 0x8419
stock_hid_class_in:   .word 0x85fd
