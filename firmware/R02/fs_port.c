/* FatFs is single-owner, polling from the CDC loop only. The filesystem
 * is unmounted before the same SD card is exposed as a USB disk. */
#include "sdcard.h"
#include "fatfs/ff.h"
#include "fatfs/diskio.h"

static r02_sd_info card;
static bool opened;
static void idle(void){}
DSTATUS disk_initialize(BYTE drive)
{
    if(drive || !r02_sd_inserted())return STA_NOINIT;
    if(!opened)opened=r02_sd_open(&card,idle);
    return opened?(card.write_protected?STA_PROTECT:0):STA_NOINIT;
}
DSTATUS disk_status(BYTE drive)
{
    return drive || !opened || !r02_sd_inserted()?STA_NOINIT:card.write_protected?STA_PROTECT:0;
}
void book_disk_off(void){opened=false;r02_sd_off();}
static DRESULT io(BYTE drive,BYTE *p,LBA_t sector,UINT n,bool write)
{
    if(disk_status(drive)&STA_NOINIT)return RES_NOTRDY;
    if(write && card.write_protected)return RES_WRPRT;
    if(!n || (uint64_t)sector+n>card.sectors)return RES_PARERR;
    while(n){
        unsigned take=n>8?8:n;
        if((write?r02_sd_write(sector,take,p):r02_sd_read(sector,take,p))!=take)return RES_ERROR;
        p+=take*512;sector+=take;n-=take;
    }
    return RES_OK;
}
DRESULT disk_read(BYTE d,BYTE *p,LBA_t s,UINT n){return io(d,p,s,n,false);}
DRESULT disk_write(BYTE d,const BYTE *p,LBA_t s,UINT n){return io(d,(BYTE *)p,s,n,true);}
DRESULT disk_ioctl(BYTE d,BYTE op,void *ptr)
{
    if(disk_status(d)&STA_NOINIT)return RES_NOTRDY;
    if(op==CTRL_SYNC)return r02_sd_sync()?RES_OK:RES_ERROR;
    if(op==GET_SECTOR_COUNT){*(LBA_t *)ptr=(LBA_t)card.sectors;return RES_OK;}
    if(op==GET_BLOCK_SIZE){*(DWORD *)ptr=1;return RES_OK;}
    return RES_PARERR;
}
/* Only fixed ASCII names and uppercase SHA-256 hex identifiers on the MCU. */
WCHAR ff_oem2uni(WCHAR c,WORD cp){(void)cp;return c<128?c:0;}
WCHAR ff_uni2oem(DWORD c,WORD cp){(void)cp;return c<128?c:0;}
DWORD ff_wtoupper(DWORD c){return c>='a' && c<='z'?c-32:c;}
