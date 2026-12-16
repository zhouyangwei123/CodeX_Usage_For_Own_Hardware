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
        if (id == 255) { x = left; y += 18; continue; }
        if (id == 254) id = 253 + *p++;
        const uint8_t *glyph = ink_glyph[id-1];
        for (int r=0; r<16; r++) {
            unsigned bits = (glyph[2*r] << 8) | glyph[2*r+1];
            for (int c=0; c<16; c++)
                if (bits & (0x8000 >> c)) {
                    /* Thicken isolated strokes, retain the white gap before a neighbour. */
                    int w=(c<14 && !(bits & (0x6000 >> c))) ? 2 : 1;
                    rect(x+c,y+r,w,1,white);
                }
        }
        x += 16;
    }
}
static void star(int x,int y,int r,bool white)
{
    for (int i=-r;i<=r;i++) {
        int w=(r-(i<0?-i:i));
        w=w*w/(r+1);
        rect(x-w,y+i,2*w+1,1,white);
    }
}
static void pet(const InkState *s)
{
    bool happy = s->room == 1 || (s->room>=5 && s->room<=8) || s->room>=10;
    rect(0,23,200,77,0);
    for(int i=0;i<55;i++) rect((i*53)%197,25+(i*17)%71,1,1,1);
    for(int i=0;i<8;i++) star(9+i*25,30+(i*19+s->chapter*5)%38,1+i%4,1);
    for(int side=0;side<2;side++) {
        for(int n=0;n<6;n++){
            int height=7+(n*7+s->chapter*5+side*11)%21;
            int x=side?190-n*9:3+n*9;
            rect(x,99-height,7,height,1);
            rect(x+1,101-height,5,height-2,0);
            rect(x+4,102-height,1,height-4,1);
        }
        for(int j=0;j<11;j++) rect(side?125-j:74,43+j,j+1,1,1);
        if(s->form==1)
            for(int k=0;k<3;k++)for(int j=0;j<22-k*4;j++)
                rect(side?128+j:71-j,71+k*6-j/2,2,5,1);
    }
    if(s->form==2) { star(100,32,7,1); rect(99,37,2,9,1); }
    for(int y=-25;y<=25;y++){
        int w=0;
        while((w+1)*(w+1)*25 + y*y*36 <= 22500)++w;
        rect(98-w,70+y,2*w+5,1,1);
        rect(100-w,70+y,2*w+1,1,0);
    }
    for(int x=84;x<=108;x+=24){
        if(happy){rect(x,68,9,2,1);rect(x+2,66,5,2,1);}
        else {rect(x,61,9,12,1);rect(x+3,64,5,7,0);rect(x+3,64,2,2,1);}
        for(int j=0;j<3;j++)rect(x+j*3,77,1,3,1);
        rect(x-2,94,12,4,1);
    }
    rect(96,74,2,2,1);rect(102,74,2,2,1);rect(98,76,4,2,1);
    if (s->form==1) { for(int j=0;j<28;j++) rect(83+j,81+j/3,2,2,1); rect(105,84,12,9,1);rect(107,86,8,4,0); }
    if (s->form==2) star(100,87,5,1);
    if (happy) {
        rect(53,53,6,4,1);rect(61,53,6,4,1);
        for(int i=0;i<7;i++)rect(53+i,57+i,14-i*2,1,1);
    } else {
        rect(34,48,24,16,1);
        for(int n=0;n<11;n++){rect(35+n,49+n,2,1,0);rect(55-n,49+n,2,1,0);}
    }
    switch(s->item){
    case 1: /* paper boat */
        for(int i=0;i<6;i++)rect(139+i,60+i,24-2*i,1,1);
        rect(150,46,1,14,1);
        for(int i=0;i<10;i++)rect(152,48+i,i+1,1,1);
        break;
    case 2: /* cloud lamp */
        rect(142,51,19,8,1);rect(146,47,10,8,1);star(151,65,4,1);break;
    case 3:
        rect(144,47,14,3,1);rect(146,51,10,3,1);rect(142,54,18,10,1);rect(147,58,8,2,0);break;
    case 4:
        rect(141,48,21,17,1);rect(143,50,17,13,0);
        for(int i=0;i<3;i++){rect(145+5*i,50,1,13,1);rect(144+5*i,51+i*3,3,4,1);}
        break;
    case 5:
        rect(140,54,21,5,1);rect(148,46,5,21,1);rect(143,49,15,15,1);
        rect(147,53,7,7,0);break;
    default:star(149,56,5,1);break;
    }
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
    label(q[0],6,3,0);
    const char *badge=labels[fault?13:album?24:7+s->item];
    label(badge,142,3,0);
    pet(s);
    for(unsigned j=0;j<8;j++){
        int x=6+24*j;
        rect(x,103,19,1,0);
        if(j==ch)rect(x,102,19,4,0);
        for(int k=0;k<4;k++)if(s->cards & (1u<<(4*j+k)))rect(x+5*k,107,4,2,0);
    }
    label(body,10,114,0);
    const uint8_t letters[2][7]={{14,17,17,31,17,17,17},{30,17,17,30,17,17,30}};
    for(int i=0;i<2;i++){
        int y=153+23*i;
        rect(0,y,200,1,0);rect(6,y+3,20,18,0);
        for(int row=0;row<7;row++)for(int col=0;col<5;col++)
            if(letters[i][row]&(16>>col))rect(11+2*col,y+5+2*row,2,2,1);
        label(i?b:a,34,y+4,0);
    }
}
