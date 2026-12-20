#include <string.h>
#include <stdatomic.h>
#include "freertos/FreeRTOS.h"
#include "freertos/queue.h"
#include "lwip/sockets.h"
#include "tinyusb.h"
#include "tusb.h"

static _Atomic uint32_t blocks;
static atomic_bool changed;
typedef struct {uint32_t lba,n;void *dst;} request_t;
static QueueHandle_t requests;

uint32_t tud_msc_inquiry2_cb(uint8_t lun,scsi_inquiry_resp_t *r,uint32_t n){
 uint8_t *b=(uint8_t*)r;
 b[0]=5;b[1]=128;b[2]=2;b[3]=2;b[4]=31;
 memcpy(b+8,"S3 KVM  Virtual DVD-ROM 0100",28);
 return 36;
}
bool tud_msc_is_writable_cb(uint8_t lun){return false;}
bool tud_msc_test_unit_ready_cb(uint8_t lun){
 if(!blocks){tud_msc_set_sense(lun,2,0x3a,0);return false;}
 if(atomic_exchange(&changed,false)){tud_msc_set_sense(lun,6,0x28,0);return false;}
 return true;
}
void tud_msc_capacity_cb(uint8_t lun,uint32_t *count,uint16_t *size){*count=blocks;*size=2048;}
bool tud_msc_start_stop_cb(uint8_t lun,uint8_t power,bool start,bool eject){
 if(eject&&!start)blocks=0;
 return true;
}
int32_t tud_msc_write10_cb(uint8_t lun,uint32_t lba,uint32_t off,uint8_t *b,uint32_t n){
 tud_msc_set_sense(lun,7,0x27,0);return -1;
}
int32_t tud_msc_read10_cb(uint8_t lun,uint32_t lba,uint32_t off,void *b,uint32_t n){
 uint32_t total=blocks;
 if(off||!n||n%2048||n>4096||lba>=total||n/2048>total-lba||!requests)return -1;
 request_t r={lba,n,b};
 return xQueueSend(requests,&r,0)==pdTRUE?TUD_MSC_RET_ASYNC:-1;
}
static void address(uint8_t *p,uint32_t v,bool msf){
 if(msf){v+=150;p[0]=0;p[1]=v/4500;p[2]=v/75%60;p[3]=v%75;}
 else{p[0]=v>>24;p[1]=v>>16;p[2]=v>>8;p[3]=v;}
}
int32_t tud_msc_scsi_cb(uint8_t lun,const uint8_t c[16],void *buf,uint16_t cap){
 uint8_t b[48]={0};
 int n=0;
 uint32_t total=blocks;
 switch(c[0]){
 case 0x35:case 0x2f:case 0xbb:return 0;
 case 0x43: // READ TOC
  if(!total){tud_msc_set_sense(lun,2,0x3a,0);return -1;}
  b[2]=b[3]=1;b[5]=0x14;b[6]=1;
  address(b+8,0,c[1]&2);
  n=12;
  if((c[2]&15)==0){
   if(c[6]==0xaa){b[6]=0xaa;address(b+8,total,c[1]&2);}
   else{b[13]=0x14;b[14]=0xaa;address(b+16,total,c[1]&2);n=20;}
  }
  b[1]=n-2;break;
 case 0x46: // GET CONFIGURATION, DVD-ROM
  n=16;b[3]=12;b[7]=total?16:0;b[10]=3;b[11]=4;b[13]=16;b[14]=total?1:0;break;
 case 0x5a: // MODE SENSE(10)
  n=8;b[3]=128;
  if((c[2]&63)==42||(c[2]&63)==63){b[8]=42;b[9]=18;b[10]=8;b[14]=0x29;n=28;}
  b[1]=n-2;break;
 case 0x51:n=34;b[1]=32;b[2]=14;b[3]=b[4]=b[5]=b[6]=1;break;
 default:tud_msc_set_sense(lun,5,0x20,0);return -1;
 }
 if(n>cap)n=cap;
 memcpy(buf,b,n);return n;
}
static bool receive(int fd,void *p,int len){
 while(len>0){
  int n=recv(fd,p,len,0);
  if(n<=0)return false;
  p=(uint8_t*)p+n;len-=n;
 }
 return true;
}
static void serve(int fd){
 int one=1;
 struct timeval tv={1,0};
 setsockopt(fd,IPPROTO_TCP,TCP_NODELAY,&one,sizeof(one));
 setsockopt(fd,SOL_SOCKET,SO_RCVTIMEO,&tv,sizeof(tv));
 setsockopt(fd,SOL_SOCKET,SO_SNDTIMEO,&tv,sizeof(tv));
 uint32_t count;
 if(send(fd,"S3DVD",5,0)!=5||!receive(fd,&count,4)||!count)return;
 changed=true;blocks=count;
 while(blocks){
  request_t r={0};
  bool read=xQueueReceive(requests,&r,pdMS_TO_TICKS(350))==pdTRUE;
  uint32_t msg[]={r.lba,r.n};
  uint8_t ack;
  bool ok=send(fd,msg,8,0)==8&&receive(fd,&ack,1)&&ack==75;
  if(read){
   ok=ok&&receive(fd,r.dst,r.n);
   tud_msc_async_io_done(ok?(int32_t)r.n:-1,false);
  }
  if(!ok)break;
 }
 blocks=0;
}
static void worker(void *arg){
 int s=socket(AF_INET,SOCK_STREAM,0);
 struct sockaddr_in a={.sin_family=AF_INET,.sin_port=htons(47833),.sin_addr.s_addr=INADDR_ANY};
 if(s<0||bind(s,(struct sockaddr*)&a,sizeof(a))||listen(s,1)){vTaskDelete(NULL);return;}
 for(;;){
  int fd=accept(s,NULL,NULL);
  if(fd<0){vTaskDelay(100);continue;}
  serve(fd);close(fd);
  request_t r;
  if(xQueueReceive(requests,&r,0)==pdTRUE)tud_msc_async_io_done(-1,false);
 }
}
void iso_start(void){
 requests=xQueueCreate(1,sizeof(request_t));
 if(requests)xTaskCreate(worker,"dvd",5120,NULL,5,NULL);
}
