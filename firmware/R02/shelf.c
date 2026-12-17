/* One ordinary file per indexed title, with two independent bookmark sectors.
 * Windows builds the files in MSC mode. CDC can add titles to the same folder.
 * A title is always addressed by its content identity, never its list position. */
#include "shelf.h"
#include "sdcard.h"
#include "protocol.h"
#include "fatfs/ff.h"
#include <string.h>

enum { BLOCK=4096, MAGIC=0x314b4245, FLOW=0x324b4245 };
enum { OK, NO_CARD, IO, NO_FILE, FRAGMENT, NOT_READY, EMPTY, INVALID, BUSY, STALE, FULL };
#define ROOT "R02BOOKS"
#define MARKER ROOT "/READER.ID"
typedef struct { uint32_t magic; uint8_t key[32]; uint32_t hash,blocks,nodes; } Book;
typedef struct { uint32_t seq,node; } Save;
_Static_assert(sizeof(Book)==48,"book header");
static FATFS fs;
static FIL current, other, marker, transfer;
static DIR listing;
static DWORD links[514];
static bool mounted, requested, uploading, enumerating;
static Book book,target;
static Save progress;
static uint32_t written, filled, rolling, volume_id, generation;
static uint8_t active[32],scratch[5120],block[BLOCK];
static unsigned text_size = 18, weight = 1;
unsigned shelf_weight(void) { return weight; }
unsigned shelf_text_size(void) { return text_size; }
extern void book_disk_off(void);
static uint32_t u32(const uint8_t *p){uint32_t x;memcpy(&x,p,4);return x;}
static uint16_t u16(const uint8_t *p){return p[0]+256u*p[1];}
static void put(uint8_t *p,uint32_t x){memcpy(p,&x,4);}
static void name_for(char *path,const uint8_t *key)
{
    const char digits[]="0123456789ABCDEF";
    memcpy(path,ROOT "/",9);
    for(unsigned i=0;i<12;i++){path[9+2*i]=digits[key[i]>>4];path[10+2*i]=digits[key[i]&15];}
    memcpy(path+33,".RBK",5);
}
static bool fetch(FIL *file,uint32_t at,uint8_t *p,unsigned n)
{
    UINT got;
    return (uint64_t)at+n<=f_size(file) && f_lseek(file,at)==FR_OK &&
        f_read(file,p,n,&got)==FR_OK && got==n;
}
static bool load(unsigned sector,unsigned n)
{
    return n<=10 && sector<=UINT32_MAX/512 && fetch(&current,sector*512,scratch,n*512);
}
static bool store(FIL *file,uint32_t at,unsigned n)
{
    UINT done;
    return f_lseek(file,at)==FR_OK && f_tell(file)==at && f_write(file,block,n,&done)==FR_OK &&
        done==n && f_sync(file)==FR_OK && fetch(file,at,scratch,n) && !memcmp(block,scratch,n);
}
bool shelf_take_open(void){bool x=requested;requested=false;return x;}
static void abort_put(void)
{
    if(uploading)f_close(&transfer);
    uploading=false;
}
void shelf_close(void)
{
    if(mounted){
        abort_put();
        if(current.obj.fs)f_close(&current);
        if(enumerating)f_closedir(&listing);
        f_mount(NULL,"",0);
    }
    mounted=enumerating=requested=false;
    book_disk_off();
}
void shelf_tick(void){if(mounted && !r02_sd_inserted())shelf_close();}
static bool valid(const Book *b)
{
    return b->blocks && b->blocks<=1048575u && b->nodes>2 &&
        ((b->magic==MAGIC && b->nodes<=b->blocks*512) ||
         (b->magic==FLOW && b->nodes<=b->blocks*2048u));
}
static unsigned mount(void)
{
    if(!r02_sd_inserted()){shelf_close();return NO_CARD;}
    if(mounted)return OK;
    if(f_mount(&fs,"",1)!=FR_OK){book_disk_off();return IO;}
    mounted=true;
    if(f_open(&marker,MARKER,FA_READ)!=FR_OK){shelf_close();return NO_FILE;}
    bool ok=f_size(&marker)==1536 && fetch(&marker,0,scratch,1536) && !memcmp(scratch,"R02LIB16",8);
    f_close(&marker);
    if(!ok){shelf_close();return NOT_READY;}
    volume_id=u32(scratch+8);generation=0;text_size=18;weight=1;memset(active,0,32);
    for(unsigned i=1;i<=2;i++){
        const uint8_t *p=scratch+i*512;
        if(u32(p)>generation && u32(p+36)==r02_crc32(p,36)){
            generation=u32(p);memcpy(active,p+4,32);
            /* Keep the first 40 bytes compatible with the old marker. */
            unsigned size=u32(p+40);
            text_size=(size==20 || size==22) && u32(p+44)==r02_crc32(p,44) ? size : 18;
            /* Older journals end at byte 48. Preserve their size and default to medium. */
            weight=u32(p+48)<=2 && u32(p+52)==r02_crc32(p,52) ? u32(p+48) : 1;
        }
    }
    return OK;
}
static bool remember(const uint8_t *key,unsigned size,unsigned style)
{
    if(!memcmp(active,key,32) && size==text_size && style==weight)return true;
    if(generation==UINT32_MAX)return false;
    if(f_open(&marker,MARKER,FA_READ|FA_WRITE)!=FR_OK)return false;
    memset(block,0,512);put(block,generation+1);memcpy(block+4,key,32);put(block+36,r02_crc32(block,36));
    put(block+40,size);put(block+44,r02_crc32(block,44));
    put(block+48,style);put(block+52,r02_crc32(block,52));
    bool ok=f_size(&marker)==1536 && store(&marker,512*(1+((generation+1)&1)),512);
    f_close(&marker);
    if(ok){if(active!=key)memcpy(active,key,32);generation++;text_size=size;weight=style;}
    return ok;
}
static unsigned inspect(FIL *file, Book *b,Save *v)
{
    if(!fetch(file,0,scratch,1536))return IO;
    memcpy(b,scratch,48);
    if(!valid(b)||u32(scratch+48)!=r02_crc32(scratch,48)||f_size(file)!=1536u+b->blocks*BLOCK)return INVALID;
    *v=(Save){0,2};
    for(unsigned i=1;i<=2;i++){
        uint8_t *p=scratch+i*512;
        Save x;memcpy(&x,p+40,8);
        if(!memcmp(b,p,40) && u32(p+48)==r02_crc32(p,48) &&
           x.seq>v->seq && x.node>=2 && x.node<b->nodes)*v=x;
    }
    return OK;
}
static unsigned lookup(const uint8_t *key,Book *b,Save *v)
{
    char path[38];name_for(path,key);
    FRESULT rc=f_open(&other,path,FA_READ);
    if(rc==FR_NO_FILE)return EMPTY;
    if(rc!=FR_OK)return IO;
    unsigned e=inspect(&other,b,v);f_close(&other);
    if(e==INVALID)return EMPTY;
    return e?e:memcmp(b->key,key,32)?STALE:OK;
}
static unsigned next_book(bool start,Book *b,Save *v)
{
    if(start){
        if(enumerating)f_closedir(&listing);
        enumerating=f_opendir(&listing,ROOT)==FR_OK;
    }
    if(!enumerating)return EMPTY;
    FILINFO info;
    for(;;){
        if(f_readdir(&listing,&info)!=FR_OK)return IO;
        if(!info.fname[0]){f_closedir(&listing);enumerating=false;return EMPTY;}
        if((info.fattrib&AM_DIR)||strlen(info.fname)!=28 || memcmp(info.fname+24,".RBK",4))continue;
        char path[38]=ROOT "/";
        memcpy(path+9,info.fname,29);
        if(f_open(&other,path,FA_READ)!=FR_OK)continue;
        unsigned e=inspect(&other,b,v);f_close(&other);
        if(e)continue;
        name_for(path,b->key);
        if(!memcmp(path+9,info.fname,28))return OK;
    }
}
static bool open_book(const uint8_t *key)
{
    char path[38];name_for(path,key);
    if(current.obj.fs)f_close(&current);
    if(f_open(&current,path,FA_READ|FA_WRITE)!=FR_OK)return false;
    if(inspect(&current,&book,&progress) || memcmp(key,book.key,32))return false;
    links[0]=sizeof(links)/sizeof(links[0]);
    current.cltbl=links;
    if(f_lseek(&current,CREATE_LINKMAP)!=FR_OK)current.cltbl=NULL;
    return true;
}
static bool record(unsigned node)
{
    if(node==progress.node)return true;
    if(node<2 || node>=book.nodes || progress.seq==UINT32_MAX || uploading)return false;
    Save v={progress.seq+1,node};
    memset(block,0,512);memcpy(block,&book,40);memcpy(block+40,&v,8);
    put(block+48,r02_crc32(block,48));
    if(!store(&current,512*(1+(v.seq&1)),512))return false;
    progress=v;return true;
}
static bool validate_text(const Book *b,unsigned page,uint8_t *dest);
static unsigned begin_book(const uint8_t *p)
{
    abort_put();
    memcpy(&target,p,48);if(!valid(&target))return INVALID;
    char path[38];name_for(path,target.key);
    FRESULT e=f_open(&transfer,path,FA_READ|FA_WRITE|FA_CREATE_NEW);
    if(e==FR_EXIST){
        if(f_open(&transfer,path,FA_READ|FA_WRITE)!=FR_OK)return IO;
        if(!fetch(&transfer,0,scratch,56)||memcmp(scratch,"R02DRAFT",8)||memcmp(scratch+8,&target,48)){
            f_close(&transfer);return STALE;
        }
    }else if(e!=FR_OK)return IO;
    memset(block,0,1536);memcpy(block,"R02DRAFT",8);memcpy(block+8,&target,48);
    if(!store(&transfer,0,1536)){f_close(&transfer);return FULL;}
    uploading=true;written=filled=rolling=0;return OK;
}
void shelf_request(const uint8_t *p,unsigned n,bool busy)
{
    if(n<4)return;
    uint8_t out[128]={0};memcpy(out,p,4);
    unsigned op=p[0],len=5;
    Book b;Save v;
    unsigned err=mount();
    if(err)goto done;
    if(op==0 || op==9){
        if(op==9 && n==5)err=next_book(p[4]!=0,&b,&v);
        else if(op==0 && n==36)err=lookup(p+4,&b,&v);
        else {err=INVALID;goto done;}
        out[5]=(busy?1u:0u) | ((text_size-16u)*2u) | (weight<<4);
        if(!err){
            memcpy(out+6,&b,48);memcpy(out+54,&v,8);
            if(!memcmp(active,b.key,32))out[5]|=2;
        }
        put(out+62,volume_id);len=66;
    }else if(op==8 && n==40){
        char path[38];name_for(path,p+4);
        uint32_t off=u32(p+36);
        if(off>33554432 || off%120 || f_open(&other,path,FA_READ)!=FR_OK){err=INVALID;goto done;}
        err=inspect(&other,&b,&v);
        if(!err){
            if(memcmp(b.key,p+4,32) || !fetch(&other,1536+off,out+5,120))err=INVALID;
            else len=125;
        }
        f_close(&other);
    }else if(op==5){abort_put();}
    else if(busy)err=BUSY;
    else if(op==10 && (n==9 || n==10) && !uploading){
        unsigned style=n==10?p[9]:weight;
        if(u32(p+4)!=volume_id)err=STALE;
        else if(style>2 || (p[8]!=18 && p[8]!=20 && p[8]!=22))err=INVALID;
        else {
            bool changed=p[8]!=text_size || style!=weight;
            if(!remember(active,p[8],style))err=IO;
            else {out[5]=(uint8_t)text_size;out[6]=changed;out[7]=(uint8_t)weight;len=n==10?8:7;}
        }
    }
    else if(op==1 && n==52)err=begin_book(p+4);
    else if(op==2 && uploading && n>=9 && u32(p+4)==written*BLOCK+filled &&
        n-8<=BLOCK-filled && written<target.blocks){
        memcpy(block+filled,p+8,n-8);filled+=n-8;
        if(filled<BLOCK)return;
        if(!store(&transfer,1536+written*BLOCK,BLOCK)){err=FULL;abort_put();goto done;}
        rolling=((rolling<<1)|(rolling>>31))^r02_crc32(block,BLOCK);
        written++;filled=0;
    }else if(op==3 && uploading && written==target.blocks && !filled && rolling==target.hash){
        memset(block,0,512);memcpy(block,&target,48);put(block+48,r02_crc32(block,48));
        if(!store(&transfer,0,512))err=IO;
        abort_put();
    }else if((op==6 || op==7) && n==52 && !uploading){
        err=lookup(p+8,&b,&v);
        if(err)goto done;
        if(memcmp(&b,p+4,40)||v.seq!=u32(p+44))err=STALE;
        else if(op==7){
            char path[38];name_for(path,b.key);
            if(current.obj.fs)f_close(&current);
            if(u32(p+48)!=0x544c4544 || f_unlink(path)!=FR_OK)err=IO;
        }else{
            unsigned page=u32(p+48);
            if(!open_book(b.key) || !validate_text(&book,page,NULL))err=INVALID;
            else if(!record(page)||!remember(b.key,text_size,weight))err=IO;
            else requested=true;
        }
    }else err=INVALID;
done:
    out[4]=err;protocol_send(MSG_SHELF_STATE,out,len);
}
/* Each page contains real UTF-16 text, not a 5000-byte raster.
   Only glyphs needed by this title are present. The sorted Unicode index
   is kept in RAM and glyph bitmaps are fetched by sector on demand. */
static uint8_t alphabet[30720];
static uint32_t glyphs, font, directory, page_count, body_sector;
static void dot(uint8_t *dst,unsigned x,unsigned y)
{
    if(x<200 && y<200)dst[25*y+x/8]&=~(128u>>(x%8));
}
/* Column x is bit x. Only grow thin strokes into a gap of at least two
 * pixels. Read the unchanged mask on every row, just like the desktop preview. */
static void draw_glyph(uint8_t *dest,unsigned x,unsigned y,const uint32_t *rows,unsigned w,unsigned h)
{
    uint32_t inside=(1u<<(w-1))-1;
    for(unsigned r=0;r<h;r++){
        uint32_t ink=rows[r+2],above=rows[r+1],below=rows[r+3],result=ink;
        if(weight){
            uint32_t thin=ink & (above|below) & ~(ink<<1);
            result|=(thin<<1) & ~(ink>>1) & inside;
        }
        if(weight==2 && r+1<h){
            uint32_t thin=above & ((above<<1)|(above>>1)) & ~rows[r];
            result|=thin & ~below;
        }
        for(unsigned col=0;col<w;col++)if(result&(1u<<col))dot(dest,x+col,y+r);
    }
}

static void footer(uint8_t *dst,unsigned page,unsigned pages)
{
    const uint8_t digits[11][5]={
        {62,81,73,69,62},{0,66,127,64,0},{66,97,81,73,70},{33,65,69,75,49},
        {24,20,18,127,16},{39,69,69,69,57},{60,74,73,73,48},{1,113,9,5,3},
        {54,73,73,73,54},{6,73,73,41,30},{32,16,8,4,2}};
    uint8_t seq[21];unsigned count=0;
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
static bool prepare_text(const Book *b,unsigned page,bool dest)
{
    uint32_t data=3,total=b->blocks*8u;
    if(page<2 || page>=b->nodes)return false;
    if(!dest || !glyphs){
        if(!load(data,1) || u32(scratch)!=b->magic)return false;
        uint32_t count=u32(scratch+4),dict=u32(scratch+8);
        uint32_t f=u32(scratch+12),d=u32(scratch+16);
        if(!count || count>10240 || !dict || dict>=total)return false;
        if(b->magic==FLOW){
            /* Three independent page directories, one UTF-16 stream. */
            const uint8_t *slot=scratch+28+12*((text_size-18)/2);
            f=u32(slot);d=u32(slot+4);page_count=u32(slot+8);body_sector=u32(scratch+12);
            if(u32(scratch+24)!=b->nodes-2 || !page_count || page_count>b->nodes-2 ||
               f>=total || d>=total || body_sector>=total ||
               dict+(count*3+511)/512>f || f+(count+7)/8>d ||
               d+(page_count+31)/32>body_sector || (b->nodes-2)>(total-body_sector)*256u)return false;
        }else if(f>=total || d>=total || dict+(count*3+511)/512>f ||
                 f+(count+15)/16>d || d+(b->nodes+61)/64>total)return false;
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
    }
    return true;
}

static bool validate_text(const Book *b,unsigned page,uint8_t *dest)
{
    if(!prepare_text(b,page,dest!=NULL))return false;
    if(!dest)return true;
    unsigned data=3, total=b->blocks*8u, i=page-2;
    if(!load(data+directory+i/64,1))return false;
    const uint8_t *entry=scratch+8*(i%64);
    uint32_t pos=u32(entry),n=u16(entry+4),crc=u16(entry+6);
    if(!n || n>480 || (n&1) || pos>total*512-n || pos<directory*512)return false;
    if(!load(data+pos/512,1+((pos%512+n)>512)))return false;
    uint8_t text[480];memcpy(text,scratch+pos%512,n);
    if((r02_crc32(text,n)&65535u)!=crc)return false;
    memset(dest,255,R02_IMAGE_SIZE);
    /* 11 full-width or 22 half-width cells, 9 rows. Scale each
     * stored 16 px glyph about pixel centers, leaving the footer fixed. */
    unsigned left=1,top=5; /* Legacy books keep their original line breaks. */
    unsigned x=left,y=top,cache=UINT32_MAX;
    for(i=0;i<n;i+=2){
        unsigned code=u16(text+i);
        if(code==10){x=left;y+=20;continue;}
        unsigned lo=0,hi=glyphs;
        while(lo<hi){
            unsigned mid=lo+(hi-lo)/2;
            if(u16(alphabet+2*mid)<code)lo=mid+1;else hi=mid;
        }
        if(lo==glyphs || u16(alphabet+2*lo)!=code)return false;
        unsigned width=alphabet[2*glyphs+lo];
        if(width!=8 && width!=16)return false;
        width=width*18/16;
        if(x+width>left+11*18 || y>top+160)return false;
        if(cache!=lo/16){
            cache=lo/16;
            if(!load(data+font+cache,1))return false;
        }
        const uint8_t *g=scratch+(lo%16)*32;
        uint32_t mask[18+3]={0};
        for(unsigned r=0;r<18;r++){
            unsigned sy=(2*r+1)*8/18;
            for(unsigned col=0;col<width;col++){
                unsigned sx=(2*col+1)*8/18;
                if(g[2*sy+sx/8]&(128u>>(sx%8)))mask[r+2]|=1u<<col;
            }
        }
        draw_glyph(dest,x,y,mask,width,18);
        x+=width;
    }
    footer(dest,page-1,b->nodes-2);
    return true;
}
/* EBK2 bookmark = first visible UTF-16 offset + 2, independent of size.
 * Each 16-byte page entry has a start, length, text CRC and eight row lengths. */
static bool page_entry(unsigned i,uint8_t *entry)
{
    if(i>=page_count || !load(3+directory+i/32,1))return false;
    memcpy(entry,scratch+16*(i%32),16);
    return true;
}

static bool draw_flow(unsigned key,uint8_t *dest)
{
    if(!prepare_text(&book,progress.node,true))return false;
    uint32_t anchor=progress.node-2,lo=0,hi=page_count;
    uint8_t entry[16];
    while(lo+1<hi){
        unsigned mid=(lo+hi)/2;
        if(!page_entry(mid,entry))return false;
        if(u32(entry)<=anchor)lo=mid;else hi=mid;
    }
    if(!page_entry(lo,entry))return false;
    if(key==1 && lo+1<page_count){
        if(!page_entry(++lo,entry))return false;
        anchor=u32(entry);
    }else if(key==2){
        /* The first back press reveals the hidden prefix after resizing. */
        if(anchor==u32(entry) && lo && !page_entry(--lo,entry))return false;
        anchor=u32(entry);
    }
    uint32_t start=u32(entry),n=u16(entry+4);
    if(!n || n>192 || start>=book.nodes-2 || n>book.nodes-2-start ||
        anchor<start || anchor-start>=n)return false;
    uint8_t text[384];
    if(!fetch(&current,(3+body_sector)*512+start*2,text,n*2) ||
       (uint16_t)r02_crc32(text,n*2)!=u16(entry+6))return false;
    memset(dest,255,R02_IMAGE_SIZE);
    unsigned rows=17-text_size/2, pitch=text_size+(text_size==18?4:text_size==20?6:8);
    unsigned left=text_size==22?12:10,top=(184-(rows-1)*pitch-text_size)/2;
    unsigned at=0,y=top,cache=UINT32_MAX;
    for(unsigned row=0;row<rows && at<n;row++){
        unsigned end=at+entry[8+row],x=left;
        if(end<=at || end>n)return false;
        if(end<=anchor-start){at=end;continue;}
        if(at<anchor-start)at=anchor-start;
        for(;at<end;at++){
            unsigned code=u16(text+2*at);
            if(code==10)continue;
            unsigned a=0,b=glyphs;
            while(a<b){
                unsigned m=(a+b)/2;
                if(u16(alphabet+2*m)<code)a=m+1;else b=m;
            }
            if(a==glyphs || u16(alphabet+2*a)!=code)return false;
            unsigned w=alphabet[2*glyphs+a];
            if(w!=8 && w!=16)return false;
            w=w*text_size/16;
            if(x+w>200-left)return false;
            if(cache!=a/8){
                cache=a/8;
                if(!load(3+font+cache,1))return false;
            }
            const uint8_t *g=scratch+64*(a%8);
            uint32_t mask[22+3]={0};
            unsigned bit=0;
            for(unsigned r=0;r<text_size;r++)for(unsigned col=0;col<w;col++,bit++)
                if(g[bit/8]&(128u>>(bit%8)))mask[r+2]|=1u<<col;
            draw_glyph(dest,x,y,mask,w,text_size);
            x+=w;
        }
        y+=pitch;
    }
    if(at!=n)return false;
    footer(dest,lo+1,page_count);
    return record(anchor+2);
}

bool shelf_draw(unsigned key,uint8_t *pixels)
{
    if(key==0){
        if(uploading || mount())return false;
        if(!generation || !open_book(active)){
            Book b;Save v;
            if(next_book(true,&b,&v)||!open_book(b.key))return false;
        }
        glyphs=0;
    }else if(!mounted || !r02_sd_inserted())return false;
    if(book.magic==FLOW)return draw_flow(key,pixels);
    unsigned page=progress.node;
    if(key==1 && page+1<book.nodes)page++;
    if(key==2 && page>2)page--;
    if(!validate_text(&book,page,pixels))return false;
    return record(page);
}
