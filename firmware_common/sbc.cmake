# Both transports use the encoder from the pinned Pico SDK, without a Bluetooth host stack.
set(sbc_encoder_dir "${PICO_SDK_PATH}/lib/btstack/3rd-party/bluedroid/encoder")
target_include_directories(${PROJECT_NAME} PRIVATE "${CMAKE_CURRENT_LIST_DIR}" "${sbc_encoder_dir}/include")
target_sources(${PROJECT_NAME} PRIVATE
    "${CMAKE_CURRENT_LIST_DIR}/uab_sbc.c"
    "${sbc_encoder_dir}/srce/sbc_analysis.c"
    "${sbc_encoder_dir}/srce/sbc_dct.c"
    "${sbc_encoder_dir}/srce/sbc_dct_coeffs.c"
    "${sbc_encoder_dir}/srce/sbc_enc_bit_alloc_mono.c"
    "${sbc_encoder_dir}/srce/sbc_enc_bit_alloc_ste.c"
    "${sbc_encoder_dir}/srce/sbc_enc_coeffs.c"
    "${sbc_encoder_dir}/srce/sbc_encoder.c"
    "${sbc_encoder_dir}/srce/sbc_packing.c")
