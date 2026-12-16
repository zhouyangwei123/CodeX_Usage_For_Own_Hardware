#include "sdcard.h"
#include <assert.h>
#include <string.h>
uint8_t *mock_sd;
uint32_t mock_size;
bool mock_removed;
bool r02_sd_inserted(void){return mock_sd && !mock_removed;}
void r02_sd_off(void){}
bool r02_sd_open(r02_sd_info *i, void (*idle)(void))
{
    (void)idle;
    *i=(r02_sd_info){mock_size,true,false};return r02_sd_inserted();
}
unsigned r02_sd_read(uint32_t sector,unsigned n,uint8_t *p)
{
    if(!r02_sd_inserted() || sector+n>mock_size)return 0;
    memcpy(p,mock_sd+sector*512u,n*512u);return n;
}
unsigned r02_sd_write(uint32_t sector,unsigned n,const uint8_t *p)
{
    assert(sector>=136 && sector+n<=136+65536);
    if(!r02_sd_inserted() || sector+n>mock_size)return 0;
    memcpy(mock_sd+sector*512u,p,n*512u);return n;
}
