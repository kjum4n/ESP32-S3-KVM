#include <string.h>
#include "esp_system.h"
#include "esp_wifi.h"
#include "esp_event.h"
#include "esp_netif.h"
#include "nvs_flash.h"
#include "tinyusb.h"
#include "tinyusb_default_config.h"
#include "tusb.h"
#include "lwip/sockets.h"
#include "password.h"

static const uint8_t kb[]={TUD_HID_REPORT_DESC_KEYBOARD()};
static const uint8_t ms[]={TUD_HID_REPORT_DESC_MOUSE()};
#define LEN (TUD_CONFIG_DESC_LEN+2*TUD_HID_DESC_LEN+TUD_MSC_DESC_LEN)
static const uint8_t cfg[]={
 TUD_CONFIG_DESCRIPTOR(1,3,0,LEN,0,100),
 TUD_HID_DESCRIPTOR(0,0,HID_ITF_PROTOCOL_KEYBOARD,sizeof(kb),0x81,16,1),
 TUD_HID_DESCRIPTOR(1,0,HID_ITF_PROTOCOL_MOUSE,sizeof(ms),0x82,16,1),
 TUD_MSC_DESCRIPTOR(2,0,0x03,0x83,64)};
static const char *strings[]={(const char[]){9,4},"Local KVM","S3 KVM","KVM002"};
const uint8_t *tud_hid_descriptor_report_cb(uint8_t i){return i?ms:kb;}
uint16_t tud_hid_get_report_cb(uint8_t i,uint8_t id,hid_report_type_t t,uint8_t *b,uint16_t n){
 if(t!=HID_REPORT_TYPE_INPUT)return 0;
 int len=i?5:8;
 if(n<len)return 0;
 memset(b,0,len);
 return len;
}
void tud_hid_set_report_cb(uint8_t i,uint8_t id,hid_report_type_t t,const uint8_t *b,uint16_t n){}
static bool report(int i,uint8_t *data){
 for(int k=0;k<60;k++){
  if(!tud_mounted()||tud_suspended())return false;
  if(tud_hid_n_ready(i))return tud_hid_n_report(i,0,data,i?(tud_hid_n_get_protocol(i)?5:3):8);
  vTaskDelay(1);
 }
 return false;
}
static void session(int fd){
 struct timeval tv={0,550000};
 int one=1;
 setsockopt(fd,SOL_SOCKET,SO_RCVTIMEO,&tv,sizeof(tv));
 setsockopt(fd,SOL_SOCKET,SO_SNDTIMEO,&tv,sizeof(tv));
 setsockopt(fd,IPPROTO_TCP,TCP_NODELAY,&one,sizeof(one));
 uint8_t pkt[13],last[13]={0};
 if(!tud_mounted()||tud_suspended()){send(fd,"NOUSB",5,0);return;}
 if(send(fd,"S3KV1",5,0)!=5)return;
 while(tud_mounted()&&!tud_suspended()){
  int pos=0;
  while(pos<13){
   int n=recv(fd,pkt+pos,13-pos,0);
   if(n<=0)return;
   pos+=n;
  }
  if(pkt[0]!=0x53||!tud_mounted()||tud_suspended())return;
  // Full key state, then buttons, relative X/Y and two wheel axes.
  uint8_t key[8]={pkt[1],0};
  memcpy(key+2,pkt+2,6);
  if(memcmp(pkt+1,last+1,7)&&!report(0,key))return;
  if((pkt[8]!=last[8]||pkt[9]||pkt[10]||pkt[11]||pkt[12])&&!report(1,pkt+8))return;
  memcpy(last,pkt,13);
  if(send(fd,"K",1,0)!=1)return;
 }
}
void iso_start(void);
void app_main(void){
 tinyusb_config_t usb=TINYUSB_DEFAULT_CONFIG();
 usb.descriptor.full_speed_config=cfg;
 usb.descriptor.string=strings;
 usb.descriptor.string_count=4;
 ESP_ERROR_CHECK(tinyusb_driver_install(&usb));
 ESP_ERROR_CHECK(nvs_flash_init());
 ESP_ERROR_CHECK(esp_netif_init());
 ESP_ERROR_CHECK(esp_event_loop_create_default());
 esp_netif_create_default_wifi_ap();
 wifi_init_config_t init=WIFI_INIT_CONFIG_DEFAULT();
 ESP_ERROR_CHECK(esp_wifi_init(&init));
 wifi_config_t ap={.ap={.ssid="S3-KVM",.password=PASSWORD,.authmode=WIFI_AUTH_WPA2_PSK,.channel=6,.max_connection=1}};
 ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_AP));
 ESP_ERROR_CHECK(esp_wifi_set_config(WIFI_IF_AP,&ap));
 ESP_ERROR_CHECK(esp_wifi_start());
 iso_start();
 int s=socket(AF_INET,SOCK_STREAM,0);
 struct sockaddr_in addr={.sin_family=AF_INET,.sin_port=htons(47832),.sin_addr.s_addr=INADDR_ANY};
 if(s<0||bind(s,(struct sockaddr*)&addr,sizeof(addr))||listen(s,1))esp_restart();
 for(;;){
  int fd=accept(s,NULL,NULL);
  if(fd<0){vTaskDelay(100);continue;}
  session(fd);
  close(fd);
  uint8_t zero[8]={0};
  while(tud_mounted() && (!report(0,zero)||!report(1,zero)))vTaskDelay(50);
 }
}


