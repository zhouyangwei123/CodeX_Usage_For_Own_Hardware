/* Host/firmware integration fixture. Uses the actual pages, shelf and Ink Post
 * code with an in-memory TF card. Deliberately no physical USB support. */
#define main pages_test_entry
#include "pages_test.c"
#undef main

__declspec(dllexport) void card_start(void)
{
    if(!mock_sd)mock_volume();
    shelf_close();r02_pages_init();r02_pages_set_online(true);r02_pages_poll(1,idle);
}

__declspec(dllexport) int card_send(uint8_t *p,int n,uint8_t *dest)
{
    type=0;r02_pages_set_online(true);
    shelf_request(p,n,false);
    if(type!=MSG_SHELF_STATE)return 0;
    int len=frame_length;memcpy(dest,frame,len);
    if(shelf_take_open()) {
        r02_pages_init();r02_pages_set_online(true);
        uint8_t on[]={7,1,0,0};
        r02_pages_message(MSG_INK_CTRL,on,4);
        r02_pages_poll(2,idle);
    }
    return len;
}
__declspec(dllexport) void card_press(int ms,uint8_t *pixels)
{
    static uint32_t now=100;
    r02_pages_set_online(false);
    r02_pages_key(true,now);r02_pages_key(true,now+30);
    r02_pages_key(true,now+ms);r02_pages_key(false,now+ms);r02_pages_key(false,now+ms+35);
    now+=ms+200;r02_pages_poll(now,idle);memcpy(pixels,shown_bitmap,5000);
}

__declspec(dllexport) void card_frame(uint8_t *pixels){memcpy(pixels,shown_bitmap,5000);}
