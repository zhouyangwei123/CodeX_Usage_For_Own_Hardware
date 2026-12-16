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
    assert(sector>=1 && sector+n<=mock_size);
    if(!r02_sd_inserted() || sector+n>mock_size)return 0;
    memcpy(mock_sd+sector*512u,p,n*512u);return n;
}

#include <stdlib.h>
bool r02_sd_sync(void){return !mock_removed;}
static void word(uint8_t *p,uint32_t v){memcpy(p,&v,4);}
void mock_volume(void)
{
    mock_size=131072;
    mock_sd=calloc(mock_size,512);assert(mock_sd);
    uint8_t *boot=mock_sd,*fat=boot+32*512,*root=fat+1024*512,*dir=root+512,*id=dir+512;
    memcpy(boot,"\xeb\x58\x90" "MSDOS5.0",11);
    boot[12]=2;boot[13]=1;boot[14]=32;boot[16]=1;boot[21]=248;
    word(boot+32,mock_size);word(boot+36,1024);word(boot+44,2);boot[48]=1;
    memcpy(boot+82,"FAT32   ",8);boot[510]=85;boot[511]=170;
    word(fat,0xffffff8);word(fat+4,0xfffffff);word(fat+8,0xfffffff);word(fat+12,0xfffffff);
    word(fat+16,5);word(fat+20,6);word(fat+24,0xfffffff);
    memcpy(root,"R02BOOKS   ",11);root[11]=16;root[26]=3;
    memcpy(dir,".          ",11);dir[11]=16;dir[26]=3;
    memcpy(dir+32,"..         ",11);dir[43]=16;
    memcpy(dir+64,"READER  ID ",11);dir[75]=32;dir[90]=4;word(dir+92,1536);
    memcpy(id,"R02LIB16",8);word(id+8,421);
}
