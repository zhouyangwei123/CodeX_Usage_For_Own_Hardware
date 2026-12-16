/* Build the real firmware renderer for Windows and walk every route. */
#include "ink.h"
#include "paper.h"
#include <assert.h>
#include <stdio.h>
#include <string.h>
static struct { uint8_t left[32], frame[5000], right[32]; } guarded;
static void render(InkState *s,bool fault)
{
    memset(&guarded,0x6c,sizeof(guarded));
    ink_render(s,guarded.frame,fault);
    for(unsigned k=0;k<32;k++)
        assert(guarded.left[k]==0x6c && guarded.right[k]==0x6c);
}
static void save(InkState s,const char *name)
{
    render(&s,false);
    FILE *out=fopen(name,"wb");
    assert(out && fwrite(guarded.frame,1,sizeof guarded.frame,out)==5000);
    fclose(out);
}
int main(void)
{
    InkState s={0};
    for(int chapter=0;chapter<8;chapter++) {
        for(unsigned path=0;path<4;path++) {
            s.chapter=chapter;s.room=0;ink_choice(&s,false);
            ink_choice(&s,(path&2)!=0);ink_choice(&s,(path&1)!=0);
            assert(s.room==5+path && (s.cards&(1u<<(4*chapter+path))));
        }
    }
    assert(s.cards==UINT32_MAX);
    s.room=1;
    for(unsigned i=0;i<32;i++){ink_choice(&s,i==0);assert(s.room==10+i);}
    ink_choice(&s,true);assert(s.room==0);
    for(int form=0;form<3;form++)for(int item=0;item<6;item++)
        for(int room=0;room<42;room++)for(int ch=0;ch<8;ch++){
            s.form=form;s.room=room;s.chapter=ch;s.item=item;render(&s,false);
        }
    save((InkState){0,0,0,0,0},"ink-home.bin");
    save((InkState){3,0,2,1,1},"ink-letter.bin");
    save((InkState){7,4,4,5,2},"ink-power.bin");
    save((InkState){255,3,5,2,2},"ink-card.bin");
    puts("PASS 32 endings, full album and 6048 frame guard checks");
    return 0;
}
