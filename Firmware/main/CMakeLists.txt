idf_component_register(SRCS "main.c" "iso.c" INCLUDE_DIRS "." REQUIRES esp_wifi esp_event esp_netif nvs_flash esp_tinyusb esp_driver_uart lwip esp_timer)
