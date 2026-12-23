#pragma once
#include <limits.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>
#include "cJSON.h"

/* Core-1 control serialization. Yield between values while retaining cJSON's
 * exact string escaping and numeric representation. The callback must neither
 * mutate the tree nor re-enter JSON/control processing. */
typedef struct {char *buffer;size_t capacity,used;void(*service)(void*);void *context;} uab_json_writer_t;
static inline void uab_json_service(uab_json_writer_t*w){if(w->service)w->service(w->context);}
static inline int uab_json_character(uab_json_writer_t*w,char c){if(w->used+1>=w->capacity)return 0;w->buffer[w->used++]=c;w->buffer[w->used]=0;return 1;}
// GET_STATS contains hundreds of small counters. Avoid invoking printf
// for every integer while the same core is serving the audio socket.
static inline int uab_json_uint32(uab_json_writer_t*w,uint32_t n){
 char digits[10];size_t count=0;
 do{digits[count++]=(char)('0'+n%10u);n/=10u;}while(n);
 if(count>=w->capacity-w->used)return 0;
 while(count)w->buffer[w->used++]=digits[--count];
 w->buffer[w->used]=0;
 return 1;
}
static inline int uab_json_scalar(uab_json_writer_t*w,const cJSON*value){
 uab_json_service(w);size_t remaining=w->capacity-w->used;
 if(cJSON_IsNumber(value)){
  double n=value->valuedouble;
  if(n>=0 && n<=UINT32_MAX && n==(double)(uint32_t)n)
   return uab_json_uint32(w,(uint32_t)n);
 }
 if(remaining>INT_MAX||!cJSON_PrintPreallocated((cJSON*)value,w->buffer+w->used,(int)remaining,0))return 0;
 w->used+=strlen(w->buffer+w->used);uab_json_service(w);return 1;
}
// Fast path for plain protocol keys. Retain cJSON escaping for every
// string which could require it, including control characters.
static inline int uab_json_key(uab_json_writer_t*w,const char*name){
 uab_json_service(w);
 size_t length=0;
 while(name[length]){
  unsigned char c=(unsigned char)name[length];
  if(c<32||c=='"'||c=='\\'){
   cJSON key={0};key.type=cJSON_String;key.valuestring=(char*)name;
   return uab_json_scalar(w,&key);
  }
  ++length;
 }
 if(length+2>=w->capacity-w->used)return 0;
 w->buffer[w->used++]='"';
 memcpy(w->buffer+w->used,name,length);w->used+=length;
 return uab_json_character(w,'"');
}
static inline int uab_json_value(uab_json_writer_t*w,const cJSON*value,unsigned depth){
 if(!value||depth>32)return 0;uab_json_service(w);
 int object=cJSON_IsObject(value),array=cJSON_IsArray(value);
 if(!object&&!array)return uab_json_scalar(w,value);
 if(!uab_json_character(w,object?'{':'['))return 0;
 for(const cJSON*child=value->child;child;child=child->next){
  if(child!=value->child&&!uab_json_character(w,','))return 0;
  if(object&&(!child->string||!uab_json_key(w,child->string)||!uab_json_character(w,':')))return 0;
  if(!uab_json_value(w,child,depth+1))return 0;
 }
 uab_json_service(w);return uab_json_character(w,object?'}':']');
}
static inline int uab_json_print(cJSON*value,char*buffer,size_t capacity,void(*service)(void*),void*context){
 if(!buffer||!capacity)return 0;buffer[0]=0;uab_json_writer_t writer={buffer,capacity,0,service,context};return uab_json_value(&writer,value,0);
}
