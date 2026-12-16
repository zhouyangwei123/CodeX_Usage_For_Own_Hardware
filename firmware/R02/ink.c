/* Ink Post. No filesystem, network, clock or host needed. */
#include "ink.h"
#include "paper.h"
#include "ink_text.h"
#include <string.h>

/* 0 lobby, 1 cuddle, 2 letter, 3/4 branch, 5..8 postcard, 9 select, 10..41 album */
void ink_choice(InkState *s, bool b)
{
    uint8_t r = s->room;
    if (!r) r = b ? 1 : 2;
    else if (r == 1) r = b ? 10 : 9;
    else if (r == 2) r = b ? 4 : 3;
    else if (r <= 4) {
        r = 5 + (r - 3) * 2 + b;
        s->cards |= 1u << (s->chapter * 4 + r - 5);
    } else if (r <= 8) {
        if (!b) { s->chapter = (s->chapter + 1) % 8; r = 0; }
        else r = 2;
    } else if (r == 9) {
        if (!b) r = 0;
        else s->chapter = (s->chapter + 1) % 8;
    } else {
        if (b || !s->cards) r = 0;
        else r = 10 + (r - 9) % 32;
    }
    if (r >= 10 && s->cards)
        while (!(s->cards & (1u << (r-10)))) r = 10 + (r-9)%32;
    s->room = r;
}

static uint8_t *screen;
static void rect(int x, int y, int w, int h, bool white)
{
    for (int row=y; row<y+h; ++row)
        for (int j=x; j<x+w; ++j) {
            unsigned char *p = screen + row * 25 + j / 8;
            unsigned mask = 128u >> (j%8);
            if (white) *p |= mask;
            else *p &= ~mask;
        }
}
static void label(const char *str, int x, int y, bool white)
{
    const uint8_t *p = (const uint8_t *)str;
    int left = x;
    while (*p) {
        unsigned id = *p++;
        if (id == 255) { x = left; y += 24; continue; }
        if (id == 254) id = 253 + *p++;
        const uint8_t *glyph = ink_glyph[id-1];
        for (int r=0; r<16; r++) {
            unsigned bits = (glyph[2*r] << 8) | glyph[2*r+1];
            for (int c=0; c<16; c++)
                if (bits & (0x8000 >> c)) {
                    /* Thicken isolated strokes, retain the white gap before a neighbour. */
                    int w=(c<14 && !(bits & (0x6000 >> c))) ? 2 : 1;
                    rect(x+c,y+r,w,1,white);
                    if(r<14 && !(ink_glyph[id-1][2*r+2+c/8] & (128u>>(c%8))) &&
                       !(ink_glyph[id-1][2*r+4+c/8] & (128u>>(c%8))))
                        rect(x+c,y+r+1,1,1,white);
                }
        }
        x += 16;
    }
}
static void seal(unsigned form)
{
    /* A small envelope; the rest of the frame is reserved for reading. */
    rect(7,8,20,14,0);rect(8,9,18,12,1);
    for(int n=0;n<10;n++){rect(8+n,9+n*3/4,1,2,0);rect(25-n,9+n*3/4,1,2,0);}
    if(form==1){rect(4,12,4,1,0);rect(3,15,5,1,0);}
    if(form==2){rect(25,3,1,7,0);rect(22,6,7,1,0);}
}
void ink_render(const InkState *s,uint8_t *dst,bool fault)
{
    screen=dst;memset(dst,255,R02_IMAGE_SIZE);
    unsigned r=s->room, album=r>=10, ch=album&&s->cards?(r-10)/4:s->chapter;
    const char *const *q=story[ch];
    const char *a=labels[0],*b=labels[1],*body=labels[s->item?13+s->item:19];
    if(r==1){body=labels[2];a=labels[25];b=labels[20];}
    if(r==2 || r==3 || r==4){int n=1+3*(r-2); body=q[n];a=q[n+1];b=q[n+2];}
    if(r>=5&&r<=8){body=q[10+r-5];a=labels[5];b=labels[6];}
    if(r==9){body=q[0];a=labels[25];b=labels[26];}
    if(album){body=s->cards?q[10+(r-10)%4]:labels[22];a=labels[23];b=labels[21];}
    seal(s->form);
    label(q[0],34,7,0);
    const char *badge=labels[fault?13:album?24:7+s->item];
    label(badge,144,7,0);
    rect(6,29,188,1,0);
    for(unsigned j=0;j<8;j++){
        int x=6+24*j;
        rect(x,138,19,1,0);
        if(j==ch)rect(x,137,19,4,0);
        for(int k=0;k<4;k++)if(s->cards & (1u<<(4*j+k)))rect(x+5*k,143,4,2,0);
    }
    label(body,10,68,0);
    const uint8_t letters[2][7]={{14,17,17,31,17,17,17},{30,17,17,30,17,17,30}};
    for(int i=0;i<2;i++){
        int y=153+23*i;
        rect(0,y,200,1,0);rect(6,y+3,20,18,0);
        for(int row=0;row<7;row++)for(int col=0;col<5;col++)
            if(letters[i][row]&(16>>col))rect(11+2*col,y+5+2*row,2,2,1);
        label(i?b:a,34,y+4,0);
    }
}
