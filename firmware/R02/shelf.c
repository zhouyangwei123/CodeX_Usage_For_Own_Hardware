/* R02INK.BIN is a normal, PC-preallocated 32 MiB file. Never edit FAT,
 * directory or partition sectors. Only use a preallocated extent
 * after validating its name, size, allocation and the file marker. */
#include "shelf.h"
#include "sdcard.h"
#include "protocol.h"
#include <string.h>

enum { SECTORS=65536, SLOTS=8, STRIDE=8190, BLOCK=4096, LEGACY=0x334b4e49, MAGIC=0x314b4245 };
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
static unsigned slot;
static bool requested;
static uint32_t latest;
static bool validate_text(unsigned s,const Book *b,unsigned page,uint8_t *dest);
bool shelf_take_open(void){bool x=requested;requested=false;return x;}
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
        b->nodes>2 && b->nodes<=65536 && b->nodes<=b->blocks*512;
}
static unsigned inspect(unsigned s,Book *b,Save *v)
{
    if(!load(base(s),3))return IO;
    if(!u32(scratch))return EMPTY;
    memcpy(b,scratch,sizeof(*b));
    if(u32(scratch+48)!=r02_crc32(scratch,48))return INVALID;
    if(b->magic==LEGACY){*v=(Save){0,0};return OK;}
    if(!valid(b))return INVALID;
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
static bool newest(void)
{
    latest=0;
    bool found=false;
    for(unsigned i=0;i<SLOTS;i++){
        Book b;Save v;
        unsigned e=inspect(i,&b,&v);
        if(e==IO)return false;
        if(e || b.magic!=MAGIC || (found && v.seq<=latest))continue;
        slot=i;book=b;progress=v;latest=v.seq;found=true;
    }
    return found;
}
static bool record(unsigned s,const Book *b,Save *v,unsigned node)
{
    if(node<2 || node>=b->nodes || v->seq==UINT32_MAX || uploading)return false;
    /* Global order remembers the last opened title. Opposite parity
       always leaves this book's previous valid bookmark untouched. */
    if(latest>=UINT32_MAX-2)return false;
    Save next={latest+1,node};
    if(((next.seq^v->seq)&1)==0)next.seq++;
    latest=next.seq;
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
    uint8_t out[128]={0}; memcpy(out,p,4);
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
    }else if(op==8 && n==8 && !err && b.magic==MAGIC){
        unsigned off=u32(p+4);
        if(off>b.blocks*BLOCK-120 || off%120 || off>262144)err=INVALID;
        else if(!load(base(s)+3+off/512,1+((off%512)>392)))err=IO;
        else {memcpy(out+5,scratch+off%512,120);len=125;}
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
    }else if((op==6 || op==7) && n==52 && !err && b.magic==MAGIC){
        if(memcmp(&b,p+4,40) || v.seq!=u32(p+44))err=STALE;
        else if(op==7){
            if(u32(p+48)!=0x544C4544 || uploading)err=INVALID;
            else { memset(block,0,512);if(!store(s,0,1))err=IO; }
        }else{
            unsigned page=u32(p+48);
            if(!newest() || !validate_text(s,&b,page,NULL))err=INVALID;
            else if(!record(s,&b,&v,page))err=IO;
            else requested=true;
        }
    }else if(op==5){uploading=0;err=OK;}
    else err=INVALID;
done:
    out[4]=err;protocol_send(MSG_SHELF_STATE,out,len);
}

/* Each page contains real UTF-16 text, not a 5000-byte raster.
   Only glyphs needed by this title are present. The sorted Unicode index
   is kept in RAM and glyph bitmaps are fetched by sector on demand. */
static uint8_t alphabet[30720];
static uint32_t glyphs, font, directory;
static void dot(uint8_t *dst,unsigned x,unsigned y)
{
    if(x<200 && y<200)dst[25*y+x/8]&=~(128u>>(x%8));
}
static void footer(uint8_t *dst,unsigned page,unsigned pages)
{
    const uint8_t digits[11][5]={
        {62,81,73,69,62},{0,66,127,64,0},{66,97,81,73,70},{33,65,69,75,49},
        {24,20,18,127,16},{39,69,69,69,57},{60,74,73,73,48},{1,113,9,5,3},
        {54,73,73,73,54},{6,73,73,41,30},{32,16,8,4,2}};
    uint8_t seq[11];unsigned count=0;
    do{seq[count++]=pages%10;pages/=10;}while(pages);
    seq[count++]=10;
    do{seq[count++]=page%10;page/=10;}while(page);
    unsigned x=100-4*count;
    while(count){
        const uint8_t *d=digits[seq[--count]];
        for(unsigned i=0;i<5;i++)for(unsigned y=0;y<7;y++)
            if(d[i]&(1u<<y))dot(dst,x+i,187+y);
        x+=8;
    }
}
static bool validate_text(unsigned s,const Book *b,unsigned page,uint8_t *dest)
{
    uint32_t data=base(s)+3,total=b->blocks*8u;
    if(page<2 || page>=b->nodes || b->magic!=MAGIC)return false;
    if(!dest || !glyphs || s!=slot){
        if(!load(data,1) || u32(scratch)!=MAGIC)return false;
        uint32_t count=u32(scratch+4),dict=u32(scratch+8);
        uint32_t f=u32(scratch+12),d=u32(scratch+16);
        if(!count || count>10240 || !dict || dict>=total || f>=total || d>=total ||
           dict+(count*3+511)/512>f || f+(count+15)/16>d || d+(b->nodes+61)/64>total)return false;
        if(dest){
            glyphs=0;
            for(unsigned off=0;off<count*3;off+=5120){
                unsigned take=(count*3-off+511)/512;
                if(take>10)take=10;
                if(!load(data+dict+off/512,take))return false;
                memcpy(alphabet+off,scratch,512*take);
            }
            glyphs=count;font=f;directory=d;
        }
        if(!dest)return true;
    }
    unsigned i=page-2;
    if(!load(data+directory+i/64,1))return false;
    const uint8_t *entry=scratch+8*(i%64);
    uint32_t pos=u32(entry),n=u16(entry+4),crc=u16(entry+6);
    if(!n || n>480 || (n&1) || pos>total*512-n || pos<directory*512)return false;
    if(!load(data+pos/512,1+((pos%512+n)>512)))return false;
    uint8_t text[480];memcpy(text,scratch+pos%512,n);
    if((r02_crc32(text,n)&65535u)!=crc)return false;
    memset(dest,255,R02_IMAGE_SIZE);
    unsigned x=12,y=6,cache=UINT32_MAX;
    for(i=0;i<n;i+=2){
        unsigned code=u16(text+i);
        if(code==10){x=12;y+=20;continue;}
        unsigned lo=0,hi=glyphs;
        while(lo<hi){
            unsigned mid=lo+(hi-lo)/2;
            if(u16(alphabet+2*mid)<code)lo=mid+1;else hi=mid;
        }
        if(lo==glyphs || u16(alphabet+2*lo)!=code)return false;
        unsigned width=alphabet[2*glyphs+lo];
        if((width!=8 && width!=16) || x+width>188 || y>166)return false;
        if(cache!=lo/16){
            cache=lo/16;
            if(!load(data+font+cache,1))return false;
        }
        const uint8_t *g=scratch+(lo%16)*32;
        for(unsigned r=0;r<16;r++)for(unsigned col=0;col<width;col++)
            if(g[2*r+col/8]&(128u>>(col%8)))dot(dest,x+col,y+r);
        x+=width;
    }
    footer(dest,page-1,b->nodes-2);
    return true;
}
bool shelf_draw(unsigned key,uint8_t *pixels)
{
    if(key==0){
        if(uploading || mount() || !newest())return false;
        glyphs=0;
    }else if(!marked())return false;
    unsigned page=progress.node;
    if(key==1 && page+1<book.nodes)page++;
    if(key==2 && page>2)page--;
    if(!validate_text(slot,&book,page,pixels))return false;
    return page==progress.node || record(slot,&book,&progress,page);
}
