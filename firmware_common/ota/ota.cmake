set(UAB_OTA_SIGNING_KEY "${CMAKE_CURRENT_SOURCE_DIR}/.ota/${ota_board}.key" CACHE FILEPATH "Persistent P-256 PKCS#8 release signing key")
find_program(UAB_PWSH pwsh REQUIRED)
set(ota_signer "${CMAKE_CURRENT_LIST_DIR}/Sign-Firmware.ps1")
set(ota_public "${CMAKE_CURRENT_BINARY_DIR}/ota_public_key.h")
if(UAB_OTA_SIGNING_KEY STREQUAL "${CMAKE_CURRENT_SOURCE_DIR}/.ota/${ota_board}.key")
    set(ota_key_init -InitializeLocalKey)
endif()
execute_process(COMMAND "${UAB_PWSH}" -NoProfile -File "${ota_signer}" -KeyPath "${UAB_OTA_SIGNING_KEY}"
    -OutputPath "${ota_public}" ${ota_key_init} RESULT_VARIABLE ota_key_status)
if(NOT ota_key_status EQUAL 0)
    message(FATAL_ERROR "Could not load OTA signing key")
endif()
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${ota_signer}" "${UAB_OTA_SIGNING_KEY}")
target_include_directories(${PROJECT_NAME} PRIVATE "${CMAKE_CURRENT_BINARY_DIR}" "${CMAKE_CURRENT_LIST_DIR}/..")
target_sources(${PROJECT_NAME} PRIVATE "${CMAKE_CURRENT_LIST_DIR}/ota_update.c")
# This pinned BTstack copy uses the spelling MICO for its ECDSA bit-count helper.
set_property(SOURCE "${PICO_SDK_PATH}/lib/btstack/3rd-party/micro-ecc/uECC.c" APPEND PROPERTY
    COMPILE_DEFINITIONS ENABLE_MICRO_ECC_ECDSA ENABLE_MICO_ECC_ECDSA)
if(NOT UAB_USB_ONLY)
    target_compile_definitions(${PROJECT_NAME} PRIVATE PICO_CRT0_IMAGE_TYPE_TBYB=1)
    math(EXPR ota_minor "${PROJECT_VERSION_MINOR} * 256 + ${PROJECT_VERSION_PATCH}")
    pico_set_binary_version(${PROJECT_NAME} MAJOR ${PROJECT_VERSION_MAJOR} MINOR ${ota_minor})
    pico_hash_binary(${PROJECT_NAME})
endif()
pico_add_extra_outputs(${PROJECT_NAME})
if(NOT UAB_USB_ONLY)
    set(ota_base "${CMAKE_CURRENT_BINARY_DIR}/${PROJECT_NAME}")
    add_custom_command(OUTPUT "${ota_base}.scfw"
        COMMAND "${UAB_PWSH}" -NoProfile -File "${ota_signer}" -KeyPath "${UAB_OTA_SIGNING_KEY}"
            -OutputPath "${ota_base}.scfw" -Image "${ota_base}.bin" -Version "${PROJECT_VERSION}" -Board "${ota_board}"
        DEPENDS ${PROJECT_NAME} "${ota_signer}" "${UAB_OTA_SIGNING_KEY}" VERBATIM)
    add_custom_command(OUTPUT "${ota_base}-partitions.uf2"
        COMMAND picotool partition create "${CMAKE_CURRENT_SOURCE_DIR}/ota/partitions.json" "${ota_base}-partitions.uf2"
        DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/ota/partitions.json" VERBATIM)
    add_custom_target(${ota_board}_ota ALL DEPENDS "${ota_base}.scfw" "${ota_base}-partitions.uf2")
endif()
