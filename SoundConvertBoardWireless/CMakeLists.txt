# Generated Cmake Pico project file

cmake_minimum_required(VERSION 3.13)

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_EXPORT_COMPILE_COMMANDS ON)

# Initialise pico_sdk from installed location
# (note this can come from environment, CMake cache etc)

# == DO NOT EDIT THE FOLLOWING LINES for the Raspberry Pi Pico VS Code Extension to work ==
if(WIN32)
    set(USERHOME $ENV{USERPROFILE})
else()
    set(USERHOME $ENV{HOME})
endif()
set(sdkVersion 2.3.1)
set(toolchainVersion 15_2_Rel1)
set(picotoolVersion 2.3.1)
set(picoVscode ${USERHOME}/.pico-sdk/cmake/pico-vscode.cmake)
if (EXISTS ${picoVscode})
    include(${picoVscode})
endif()
# ====================================================================================
set(PICO_BOARD_HEADER_DIRS "${CMAKE_CURRENT_LIST_DIR}/board" CACHE STRING "Private board definitions" FORCE)
set(PICO_BOARD waveshare_rp2350b_plus_w CACHE STRING "Board type" FORCE)
set(PICO_PLATFORM rp2350-arm-s CACHE STRING "Target platform" FORCE)

# Pull in Raspberry Pi Pico SDK (must be before project)
include(pico_sdk_import.cmake)

file(STRINGS "${CMAKE_CURRENT_LIST_DIR}/../FIRMWARE_VERSION" UAB_VERSION LIMIT_COUNT 1)
project(SoundConvertBoardWireless VERSION ${UAB_VERSION} LANGUAGES C CXX ASM)
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${CMAKE_CURRENT_LIST_DIR}/../FIRMWARE_VERSION")

# Initialise the Raspberry Pi Pico SDK
set(PICO_TINYUSB_PATH "D:/GithubClone/tinyusb" CACHE PATH "TinyUSB UAC1 source")
set(PICO_FLASH_SIZE_BYTES 16777216 CACHE STRING "RP2350B-Plus-W physical flash" FORCE)
pico_sdk_init()
find_package(Python3 REQUIRED COMPONENTS Interpreter)
execute_process(COMMAND ${Python3_EXECUTABLE} ${CMAKE_CURRENT_LIST_DIR}/tools/check_dependencies.py --sdk ${PICO_SDK_PATH} --tinyusb ${PICO_TINYUSB_PATH} RESULT_VARIABLE UAB_DEPENDENCY_RESULT)
if(NOT UAB_DEPENDENCY_RESULT EQUAL 0)
    message(FATAL_ERROR "Wireless dependency pin/hash validation failed")
endif()

file(STRINGS "${PICO_TINYUSB_PATH}/src/class/audio/audio_device.h" UAB_TINYUSB_DIAGNOSTIC_API REGEX "tud_audio_n_get_feedback_state")
if(NOT UAB_TINYUSB_DIAGNOSTIC_API)
    message(FATAL_ERROR "Apply vendor/tinyusb-feedback-diagnostics.patch to the pinned TinyUSB checkout (tools/Apply-TinyUsbDiagnostics.ps1) before building")
endif()

# Add executable. Default name is the project name, version 0.1

add_executable(SoundConvertBoardWireless SoundConvertBoard.c board/board_config.c uab_indicator.c uab_boot.c uab_network.c uab_clock_observation.c uab_audio_packet.c uab_audio_tx.c uab_audio_fec.c uab_crypto.c uab_config_store.c uab_watchdog.c
        usb/usb_control_notify.c usb/usb_audio.c usb/usb_microphone.c usb/usb_descriptors.c usb/usb_host_control.c
        net/uab_net_cyw43.c net/uab_bluetooth.c config/uab_wifi_config.c config/uab_config_service.c
        protocol/uab_provision_frame.c usb/usb_cdc_config.c usb/usb_runtime.c
        vendor/cJSON/cJSON.c
        ${PICO_SDK_PATH}/lib/mbedtls/library/sha256.c
        ${PICO_SDK_PATH}/lib/mbedtls/library/constant_time.c
        ${PICO_SDK_PATH}/lib/mbedtls/library/platform_util.c)
include("${CMAKE_CURRENT_LIST_DIR}/../firmware_common/sbc.cmake")
pico_add_linker_script_override_path(SoundConvertBoardWireless ${CMAKE_CURRENT_LIST_DIR}/linker FILES pico_flash_region.ld)

pico_set_program_name(SoundConvertBoardWireless "SoundConvertBoardWireless")
pico_set_program_version(SoundConvertBoardWireless "${PROJECT_VERSION}")

# Modify the below lines to enable/disable output over UART/USB
pico_enable_stdio_uart(SoundConvertBoardWireless 1)
pico_enable_stdio_usb(SoundConvertBoardWireless 0)

# Add the standard library to the build
target_link_libraries(SoundConvertBoardWireless
        pico_stdlib hardware_pwm pico_cyw43_arch_lwip_poll pico_btstack_classic pico_btstack_cyw43)

# Add the standard include files to the build
target_include_directories(SoundConvertBoardWireless PRIVATE
        ${CMAKE_CURRENT_LIST_DIR}
        ${CMAKE_CURRENT_LIST_DIR}/usb
        ${CMAKE_CURRENT_LIST_DIR}/vendor/cJSON
        ${PICO_SDK_PATH}/lib/mbedtls/include
        ${PICO_SDK_PATH}/lib/mbedtls/library
)
target_compile_definitions(SoundConvertBoardWireless PRIVATE UAB_WIRELESS=1
        UAB_FIRMWARE_VERSION="V${PROJECT_VERSION}" UAB_VERSION_MAJOR=${PROJECT_VERSION_MAJOR}
        UAB_VERSION_MINOR=${PROJECT_VERSION_MINOR} UAB_VERSION_PATCH=${PROJECT_VERSION_PATCH}
        PICO_FLASH_BANK_STORAGE_OFFSET=0xFFC000 PICO_CORE1_STACK_SIZE=2048 PICO_STACK_SIZE=4096 PICO_FLASH_SIZE_BYTES=16777216
        MBEDTLS_CONFIG_FILE="uab_mbedtls_config.h" CJSON_NESTING_LIMIT=16)

# Add any user requested libraries
target_link_libraries(SoundConvertBoardWireless 
        hardware_spi
        hardware_dma
        pico_multicore pico_unique_id pico_rand pico_flash hardware_flash hardware_watchdog tinyusb_device m
        )

option(UAB_USB_ONLY "Skip CYW43 initialization for board/USB bring-up" OFF)
set(UAB_OTA_SIGNING_KEY "${CMAKE_CURRENT_LIST_DIR}/.ota/wireless.key" CACHE FILEPATH "Persistent P-256 PKCS#8 release signing key")
find_program(UAB_PWSH pwsh REQUIRED)
set(ota_signer "${CMAKE_CURRENT_LIST_DIR}/ota/Sign-Firmware.ps1")
set(ota_public "${CMAKE_CURRENT_BINARY_DIR}/ota_public_key.h")
if(UAB_OTA_SIGNING_KEY STREQUAL "${CMAKE_CURRENT_LIST_DIR}/.ota/wireless.key")
    set(ota_key_init -InitializeLocalKey)
endif()
execute_process(COMMAND "${UAB_PWSH}" -NoProfile -File "${ota_signer}" -KeyPath "${UAB_OTA_SIGNING_KEY}"
    -OutputPath "${ota_public}" ${ota_key_init} RESULT_VARIABLE ota_key_status)
if(NOT ota_key_status EQUAL 0)
    message(FATAL_ERROR "Could not load OTA signing key")
endif()
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${ota_signer}" "${UAB_OTA_SIGNING_KEY}")
target_include_directories(SoundConvertBoardWireless PRIVATE "${CMAKE_CURRENT_BINARY_DIR}")
target_sources(SoundConvertBoardWireless PRIVATE ota/ota_update.c)
# This pinned BTstack copy uses the spelling MICO for its ECDSA bit-count helper.
set_property(SOURCE "${PICO_SDK_PATH}/lib/btstack/3rd-party/micro-ecc/uECC.c" APPEND PROPERTY
    COMPILE_DEFINITIONS ENABLE_MICRO_ECC_ECDSA ENABLE_MICO_ECC_ECDSA)
if(NOT UAB_USB_ONLY)
    target_compile_definitions(SoundConvertBoardWireless PRIVATE PICO_CRT0_IMAGE_TYPE_TBYB=1)
    math(EXPR ota_minor "${PROJECT_VERSION_MINOR} * 256 + ${PROJECT_VERSION_PATCH}")
    pico_set_binary_version(SoundConvertBoardWireless MAJOR ${PROJECT_VERSION_MAJOR} MINOR ${ota_minor})
    pico_hash_binary(SoundConvertBoardWireless)
endif()
pico_add_extra_outputs(SoundConvertBoardWireless)
if(NOT UAB_USB_ONLY)
    set(ota_base "${CMAKE_CURRENT_BINARY_DIR}/SoundConvertBoardWireless")
    add_custom_command(OUTPUT "${ota_base}.scfw"
        COMMAND "${UAB_PWSH}" -NoProfile -File "${ota_signer}" -KeyPath "${UAB_OTA_SIGNING_KEY}"
            -OutputPath "${ota_base}.scfw" -Image "${ota_base}.bin" -Version "${PROJECT_VERSION}"
        DEPENDS SoundConvertBoardWireless "${ota_signer}" "${UAB_OTA_SIGNING_KEY}" VERBATIM)
    add_custom_command(OUTPUT "${ota_base}-partitions.uf2"
        COMMAND picotool partition create "${CMAKE_CURRENT_LIST_DIR}/ota/partitions.json" "${ota_base}-partitions.uf2"
        DEPENDS "${CMAKE_CURRENT_LIST_DIR}/ota/partitions.json" VERBATIM)
    add_custom_target(wireless_ota ALL DEPENDS "${ota_base}.scfw" "${ota_base}-partitions.uf2")
endif()





option(UAB_USB_CONTROL_NOTIFY "Experimental UAC1 status interrupt; OFF until Host acceptance" OFF)
target_compile_definitions(SoundConvertBoardWireless PRIVATE UAB_USB_CONTROL_NOTIFY=$<BOOL:${UAB_USB_CONTROL_NOTIFY}>)

# Enforce at the final linked image boundary, including the wireless blob.
target_link_options(SoundConvertBoardWireless PRIVATE "-Wl,--print-memory-usage")

target_compile_definitions(SoundConvertBoardWireless PRIVATE UAB_USB_ONLY=$<BOOL:${UAB_USB_ONLY}>)

target_link_options(SoundConvertBoardWireless PRIVATE "-Wl,-T,${CMAKE_CURRENT_LIST_DIR}/linker/layout_assert.ld")

add_custom_target(uab_wireless_dependency_check
    COMMAND ${Python3_EXECUTABLE} ${CMAKE_CURRENT_LIST_DIR}/tools/check_dependencies.py --sdk ${PICO_SDK_PATH} --tinyusb ${PICO_TINYUSB_PATH}
    VERBATIM)
add_dependencies(SoundConvertBoardWireless uab_wireless_dependency_check)
