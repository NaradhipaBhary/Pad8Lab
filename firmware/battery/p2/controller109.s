/* Controller 1.09, application mapped at 0x6000. */
.section .radio_size_hook, "ax"
    tjl radio_size

.section .radio_percent_hook, "ax"
    tjl radio_percent

.section .controller_code, "ax"
.global radio_size, radio_percent
.thumb_func
radio_size:
    /* r4 is the DMA header. Its payload type is already in the source buffer. */
    tloadr r3, diagnostic_flag
    tloadrb r5, [r3, #0]
    tcmp r5, #0
    tjne size_done
    tloadr r3, payload_type
    tloadrb r3, [r3, #0]
    tcmp r3, #0x90
    tjeq extend
    tcmp r3, #0x8d
    tjne size_done
extend:
    tmovs r5, #1
size_done:
    tjex lr

.thumb_func
radio_percent:
    tloadr r3, diagnostic_flag
    tloadrb r3, [r3, #0]
    tcmp r3, #0
    tjne measure_diagnostic
    /* Normal RF traffic must not run the stateful battery estimator again. */
    tloadr r0, cached_percent
    tloadrb r0, [r0, #0]
    tjex lr
measure_diagnostic:
    tloadr r3, stock_percent
    tjex r3

.balign 4
diagnostic_flag: .word 0x843468
payload_type:    .word 0x843980
cached_percent:  .word 0x843415
stock_percent:   .word 0xb5a9
