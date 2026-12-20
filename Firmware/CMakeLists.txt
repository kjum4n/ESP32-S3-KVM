cmake_minimum_required(VERSION 3.16)
include($ENV{IDF_PATH}/tools/cmake/project.cmake)
project(s3kvm)
# Use application MSC callbacks instead of the file-system storage adapter.
idf_component_get_property(usb_adapter espressif__esp_tinyusb COMPONENT_LIB)
foreach(cb get_maxlun inquiry test_unit_ready capacity start_stop read10 write10 scsi)
  target_compile_definitions(${usb_adapter} PRIVATE tud_msc_${cb}_cb=unused_storage_${cb})
endforeach()
