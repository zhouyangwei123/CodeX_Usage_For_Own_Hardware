/* Simulation-only adapter. The page machine, gestures, state packets and renderer
 * are compiled directly from firmware/R02. No hardware or user data involved. */
#include <string.h>
#include "paper.h"
#include "ink.h"
#include "protocol.h"

static uint8_t frame[5000], packet[10];
static InkState kept;
static bool reader;
bool ink_load(InkState *s) { *s=kept; return true; }
bool ink_store(const InkState *s) { kept=*s; return true; }
bool r02_memo_store(const uint8_t *p) {(void)p;return true;}
bool r02_startup_store(const uint8_t *p) {(void)p;return true;}
bool r02_memo_load(uint8_t *p) {(void)p;return false;}
bool r02_startup_load(uint8_t *p) {(void)p;return false;}
static void idle(void){}
bool r02_panel_refresh(const uint8_t *p, void (*cb)(void)) { (void)cb;memcpy(frame,p,5000);return true; }
uint8_t protocol_send(uint8_t type,const uint8_t *data,uint8_t length)
{
    if(type==MSG_INK_STATE && length>=10)memcpy(packet,data,10);
    return 1;
}
__declspec(dllexport) void sim_init(void){
    reader=false;r02_pages_init();r02_pages_poll(0,idle);
}
__declspec(dllexport) void sim_tick(uint32_t tick,int down){
    r02_pages_key(down!=0,tick);
    if(r02_pages_take_long_press()){
        reader=!reader;r02_pages_set_reader(reader);
        if(!reader)r02_pages_resume();
    }
    if(!reader)r02_pages_poll(tick,idle);
}
__declspec(dllexport) void sim_send(uint8_t op,uint8_t value,uint16_t rev){
    uint8_t command[4]={op,value,rev,rev>>8};
    if(!reader)r02_pages_message(MSG_INK_CTRL,command,4);
}
__declspec(dllexport) int sim_get(uint8_t *bitmap,uint8_t *state){
    r02_pages_message(MSG_INK_CTRL,NULL,0);
    memcpy(bitmap,frame,5000);memcpy(state,packet,10);
    return reader;
}

bool r02_panel_fast(const uint8_t *bitmap,const uint8_t *old,void (*idle)(void))
{ (void)old; return r02_panel_refresh(bitmap,idle); }
