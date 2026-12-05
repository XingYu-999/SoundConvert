/* Derived from Waveshare's board header and Pico SDK 2.3.1 pico2_w.h.
 * Copyright (c) 2024 Raspberry Pi (Trading) Ltd. SPDX-License-Identifier: BSD-3-Clause */
#ifndef _BOARDS_WAVESHARE_RP2350B_PLUS_W
#define _BOARDS_WAVESHARE_RP2350B_PLUS_W
pico_board_cmake_set(PICO_PLATFORM, rp2350)
pico_board_cmake_set(PICO_CYW43_SUPPORTED, 1)
pico_board_cmake_set_default(PICO_FLASH_SIZE_BYTES, (16 * 1024 * 1024))
#define WAVESHARE_RP2350B_PLUS_W 1
#define PICO_RP2350A 0
#define PICO_RP2350_A2_SUPPORTED 1
#define PICO_DEFAULT_UART 0
#define PICO_DEFAULT_UART_TX_PIN 0
#define PICO_DEFAULT_UART_RX_PIN 1
#define PICO_DEFAULT_LED_PIN 23
#define PICO_BOOT_STAGE2_CHOOSE_W25Q080 1
#define PICO_FLASH_SPI_CLKDIV 2
#ifndef PICO_FLASH_SIZE_BYTES
#define PICO_FLASH_SIZE_BYTES (16 * 1024 * 1024)
#endif
#define CYW43_WL_GPIO_COUNT 3
#define CYW43_WL_GPIO_LED_PIN 0
#define CYW43_WL_GPIO_VBUS_PIN 2
#define CYW43_PIN_WL_DYNAMIC 0
#define CYW43_DEFAULT_PIN_WL_REG_ON 36u
#define CYW43_DEFAULT_PIN_WL_DATA_OUT 37u
#define CYW43_DEFAULT_PIN_WL_DATA_IN 37u
#define CYW43_DEFAULT_PIN_WL_HOST_WAKE 37u
#define CYW43_DEFAULT_PIN_WL_CLOCK 39u
#define CYW43_DEFAULT_PIN_WL_CS 38u
/* VSYS is GPIO46/ADC6; deliberately not exported until measured. No PSRAM. */
#endif
