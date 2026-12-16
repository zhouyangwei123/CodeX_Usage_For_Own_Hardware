/* R02INK.BIN is a normal, PC-preallocated 32 MiB file. Never edit FAT,
 * directory or partition sectors. Only use an preallocated extent
 * after validating its name, size, allocation and the file marker. */
#include "shelf.h"
#include "sdcard.h"
#include "protocol.h"
#include <string.h>

enum { SECTORS=65536, SLOTS=8, STRIDE=8190, BLOCK=4096, MAGIC=0x334b4e49 };
enum { OK, NO_CARD, IO, NO_FILE, FRAGMENT, NOT_READY, EMPTY, INVALID, BUSY, STALE };
typedef struct {
    uint32_t magic;
    uint8_t key[32];
    uint32_t hash, blocks, nodes;
} Book;
typedef struct { uint32_t seq, node; } Save;
_Static_assert(sizeof(Book)==48,"pack header");
static uint8_t scratch[5120], block[BLOCK];
static uint32_t first, capacity, volume_id, uploading, written, filled, rolling;
static Book target, book;
static Save progress;
static unsigned slot, phase;
static uint16_t edges[2];
static bool frozen;
static void noop(void){}
static uint32_t u32(const uint8_t *p){uint32_t x;memcpy(&x,p,4);return x;}
static uint16_t u16(const uint8_t *p){return p[0]+256u*p[1];}
static void put(uint8_t *p,uint32_t x){memcpy(p,&x,4);}
static bool read_at(uint32_t lba,unsigned n)
{
    return n<=10 && lba<capacity && n<=capacity-lba && r02_sd_read(lba,n,scratch)==n;
}
/* Map the validated FAT chain once. A Windows-created file can have more
 * than one extent even on a nearly empty volume. No allocation on the MCU. */
static struct { uint32_t offset,lba; } spans[128];
static unsigned runs;
static bool file_io(uint32_t offset,unsigned n,uint8_t *p,bool write)
{
    if(!runs || !n || n>10 || offset>SECTORS-n)return false;
    for(unsigned j=0;j<runs;j++){
        uint32_t stop=j+1<runs?spans[j+1].offset:SECTORS;
        if(offset>=stop)continue;
        uint32_t lba=spans[j].lba+offset-spans[j].offset;
        unsigned take=n<stop-offset?n:stop-offset;
        if(lba>=capacity || take>capacity-lba)return false;
        if((write?r02_sd_write(lba,take,p):r02_sd_read(lba,take,p))!=take)return false;
        n-=take;if(!n)return true;
        offset+=take;p+=take*512;
    }
    return false;
}
static bool load(uint32_t offset,unsigned n){return file_io(offset,n,scratch,false);}
static bool marked(void)
{
    return first && r02_sd_inserted() && read_at(first,1) && !memcmp(scratch,"R02INK13",8) && u32(scratch+8)==volume_id;
}
void shelf_close(void)
{
    runs=first=uploading=0;
    r02_sd_off();
}
void shelf_tick(void)
{
    if(first && !r02_sd_inserted())shelf_close();
}
/* Support MBR / superfloppy FAT32, FAT16 and contiguous exFAT files. */
static unsigned locate(void)
{
    uint32_t start=0;
    if(!read_at(0,1))return IO;
    if(u16(scratch+11)!=512 && memcmp(scratch+3,"EXFAT   ",8)){
        start=u32(scratch+454);
        if(!start || !read_at(start,1))return NO_FILE;
    }
    uint32_t fat,root,heap,spc,dirs=0;
    bool ex=!memcmp(scratch+3,"EXFAT   ",8);
    if(ex){
        if(scratch[108]!=9 || scratch[109]>16)return NO_FILE;
        spc=1u<<scratch[109];heap=start+u32(scratch+88);fat=start+u32(scratch+80);
        root=u32(scratch+96);
    }else{
        spc=scratch[13];dirs=(u16(scratch+17)+15)/16;
        if(u16(scratch+11)!=512 || !spc || (spc&(spc-1)))return NO_FILE;
        fat=start+u16(scratch+14);
        heap=fat+scratch[16]*(dirs?u16(scratch+22):u32(scratch+36))+dirs;
        root=dirs?2:u32(scratch+44);
    }
    if(fat<=start || heap<=fat || heap>=capacity || root<2 || root-2>=(capacity-heap)/spc)return NO_FILE;
    uint32_t dir=dirs?heap-dirs:heap+(root-2)*spc;
    uint32_t cl=0; bool contiguous=false, entry=false;
    for(unsigned i=0;i<(dirs?dirs:1024);i++){
        if(!dirs && i && i%spc==0){
            if(fat+root/128>=heap || !read_at(fat+root/128,1))return IO;
            root=u32(scratch+4*(root%128))&0x0fffffffu;
            if(root<2 || root-2>=(capacity-heap)/spc)return NO_FILE;
            dir=heap+(root-2)*spc;
        }
        if(!read_at(dir+(dirs?i:i%spc),1))return IO;
        for(uint8_t *p=scratch;p<scratch+512;p+=32){
            if(!*p)return NO_FILE;
            if(ex){
                if(*p==0xc1 && cl){
                    unsigned k=0;
                    while(k<10 && u16(p+2+2*k)==(unsigned)"R02INK.BIN"[k])k++;
                    if(k==10)goto found;
                }
                cl=0;
                if(entry && *p==0xc0 && p[3]==10 && u32(p+24)==SECTORS*512u &&
                    !u32(p+28) && u32(p+8)==SECTORS*512u && !u32(p+12)){
                    cl=u32(p+20); contiguous=(p[1]&2)!=0;
                }
                entry=*p==0x85 && !(p[4]&0x11);
            }else if(!memcmp(p,"R02INK  BIN",11) && !(p[11]&0x19) && u32(p+28)==SECTORS*512u){
                cl=u16(p+26);if(!dirs)cl|=(uint32_t)u16(p+20)<<16;
                goto found;
            }
        }
    }
    return NO_FILE;
found:
    runs=0;
    unsigned per=dirs?256:128, cached=0,prev=0;
    for(unsigned off=0;off<SECTORS;off+=spc){
        if(cl<2 || cl-2>=(capacity-heap)/spc || (!dirs && cl==root))return FRAGMENT;
        uint32_t lba=heap+(cl-2)*spc;
        if(!off || prev+1!=cl){
            if(runs>=128)return FRAGMENT;
            spans[runs].offset=off;spans[runs++].lba=lba;
        }
        if(!contiguous){
            uint32_t page=fat+cl/per;
            if(page>=heap || (cached!=page && !read_at(page,1)))return IO;
            cached=page;
            prev=cl;
            cl=dirs?u16(scratch+2*(cl%per)):u32(scratch+4*(cl%per))&0x0fffffffu;
            if(off+spc>=SECTORS && cl<(dirs?0xfff8u:0x0ffffff8u))return FRAGMENT;
        }else{prev=cl;cl++;}
    }
    first=spans[0].lba;
    if(!read_at(first,1) || memcmp(scratch,"R02INK13",8))return NOT_READY;
    volume_id=u32(scratch+8);
    return OK;
}
static unsigned mount(void)
{
    if(first && marked())return OK;
    shelf_close();
    if(!r02_sd_inserted())return NO_CARD;
    r02_sd_info info;
    if(!r02_sd_open(&info,noop))return IO;
    capacity=info.sectors>UINT32_MAX?UINT32_MAX:(uint32_t)info.sectors;
    frozen=info.write_protected;
    unsigned err=locate();
    if(err)shelf_close();
    return err;
}
static uint32_t base(unsigned s){return 1+s*STRIDE;}
static bool valid(const Book *b)
{
    return b->magic==MAGIC && b->blocks>0 && b->blocks<=(STRIDE-3)/8 &&
        b->nodes>2 && b->nodes<=16384 && b->nodes<=b->blocks*512;
}
static unsigned inspect(unsigned s,Book *b,Save *v)
{
    if(!load(base(s),3))return IO;
    if(!u32(scratch))return EMPTY;
    memcpy(b,scratch,sizeof(*b));
    if(!valid(b) || u32(scratch+48)!=r02_crc32(scratch,48))return INVALID;
    *v=(Save){0,2};
    for(unsigned i=1;i<=2;i++){
        uint8_t *p=scratch+512*i;
        Save x;memcpy(&x,p+40,8);
        if(!memcmp(b,p,40) && u32(p+48)==r02_crc32(p,48) &&
            x.seq>v->seq && x.node>=2 && x.node<b->nodes)*v=x;
    }
    return OK;
}
static bool store(unsigned s,unsigned sector,unsigned n)
{
    uint32_t lba=base(s)+sector;
    return !frozen && marked() && file_io(lba,n,block,true) && load(lba,n) &&
           !memcmp(block,scratch,512*n);
}
static bool record(unsigned s,const Book *b,Save *v,unsigned node)
{
    if(node==v->node)return true;
    if(node<2 || node>=b->nodes || v->seq==UINT32_MAX || uploading)return false;
    Save next={v->seq+1,node};
    memset(block,0,512);memcpy(block,b,40);memcpy(block+40,&next,8);
    put(block+48,r02_crc32(block,48));
    if(!store(s,1+(next.seq&1),1))return false;
    *v=next;
    return true;
}
/* CDC 27/89: op, slot, tag16, argument. Ack once per 4 KiB. Header last. */
void shelf_request(const uint8_t *p,unsigned n,bool busy)
{
    if(n<4)return;
    uint8_t out[66]={0}; memcpy(out,p,4);
    unsigned op=p[0],s=p[1],len=5;
    Book b;Save v;
    unsigned err=INVALID;
    if(s>=SLOTS)goto done;
    if(op==2){
        if(!first || uploading!=s+1 || n<9 || u32(p+4)!=written*BLOCK+filled || n-8>BLOCK-filled ||
            written>=target.blocks)goto done;
        memcpy(block+filled,p+8,n-8);filled+=n-8;
        if(filled<BLOCK)return;
        if(!store(s,3+written*8,8)){err=IO;uploading=0;goto done;}
        rolling=(rolling<<1 | rolling>>31)^r02_crc32(block,BLOCK);
        written++;filled=0;err=OK;goto done;
    }
    if((err=mount()))goto done;
    err=inspect(s,&b,&v);
    if(!op){
        out[5]=busy;
        if(!err){memcpy(out+6,&b,48);memcpy(out+54,&v,8);}
        put(out+62,volume_id);len=66;
    }else if(busy)err=BUSY;
    else if(op==1 && n==52 && err==EMPTY){
        memcpy(&target,p+4,48);
        if(!valid(&target)){err=INVALID;goto done;}
        uploading=s+1;rolling=filled=written=0;err=OK;
    }else if(op==3 && err==EMPTY && uploading==s+1 && written==target.blocks &&
            !filled && rolling==target.hash){
        memset(block,0,512);memcpy(block,&target,48);put(block+48,r02_crc32(block,48));
        err=store(s,0,1)?OK:IO;
        uploading=0;
    }else if(op==4 && n==52 && !err){
        if(memcmp(&b,p+4,40) || v.seq!=u32(p+44))err=STALE;
        else if(!record(s,&b,&v,u32(p+48)))err=IO;
    }else if(op==5){uploading=0;err=OK;}
    else err=INVALID;
done:
    out[4]=err;protocol_send(MSG_SHELF_STATE,out,len);
}
/* 0=closed, 1=title, 2=on-board short story entrance, 3=reading. */
bool shelf_post(void){return phase==2;}
static bool find(unsigned start)
{
    for(unsigned i=start;i<SLOTS;i++){
        if(!inspect(i,&book,&progress)){slot=i;phase=1;return true;}
    }
    return false;
}
bool shelf_draw(unsigned key,uint8_t *pixels)
{
    bool playing=key && phase==3;
    if(!key){
        uploading=0;
        if(mount() || !find(0))return false;
    }else{
        if(!marked())return false;
        if(phase==1 && key==1){if(!find(slot+1))phase=2;}
        else if(phase==2){if(!find(0))return false;}
        else if(phase==1)phase=3;
    }
    unsigned node=phase==1?0:phase==2?1:progress.node;
    if(playing){
        node=edges[key-1];
        if(node==65535){phase=1;node=0;}
    }
    uint32_t data=base(slot)+3;
    if(node>=book.nodes || !load(data+node/64,1))return false;
    uint8_t *row=scratch+8*(node%64);
    memcpy(edges,row,4);
    uint32_t image=u32(row+4);
    if(book.blocks<2 || image>book.blocks*8-10 || !load(data+image,10) ||
       r02_crc32(scratch,5000)!=u32(scratch+5000))return false;
    memcpy(pixels,scratch,5000);
    if(phase==3 && !record(slot,&book,&progress,node))return false;
    return true;
}
