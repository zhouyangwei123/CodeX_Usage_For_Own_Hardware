using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
namespace CodexToolsHost.Paper
{
    internal sealed partial class BookSource
    {
        private sealed class MobiHuff
        {
            private sealed class Phrase { internal byte[] Bytes; internal bool Packed, Expanding; }
            private readonly List<Phrase> phrases=new List<Phrase>();
            private readonly uint[] table=new uint[256],low=new uint[33],high=new uint[33];
            private long work;
            private static void Require(bool ok){if(!ok)throw new InvalidDataException("MOBI 压缩字典无效或超过容量。");}
            internal MobiHuff(byte[] bytes,int[] entries,int header)
            {
                Require(entries[1]-header>=120);
                int start=U32(bytes,header+112),n=U32(bytes,header+116);
                Require(start>0 && n>1 && n<entries.Length && start<=entries.Length-n-1);
                int h=entries[start],len=entries[start+1]-h;
                Require(len>=24 && U32(bytes,h)==0x48554646);
                int tab=U32(bytes,h+8),range=U32(bytes,h+12);
                Require(tab>=0 && range>=0 && tab<=len-1024 && range<=len-256);
                for(int i=0;i<256;i++)table[i]=unchecked((uint)U32(bytes,h+tab+4*i));
                for(int width=1;width<=32;width++){
                    low[width]=unchecked((uint)U32(bytes,h+range+8*(width-1)));
                    high[width]=unchecked((uint)U32(bytes,h+range+8*(width-1)+4));
                }
                for(int record=start+1;record<start+n;record++){
                    int at=entries[record],end=entries[record+1];
                    Require(end-at>=16 && U32(bytes,at)==0x43444943);
                    int total=U32(bytes,at+8),bits=U32(bytes,at+12);
                    Require(total>=phrases.Count && total<=262144 && bits>=0 && bits<=16);
                    int take=Math.Min(1<<bits,total-phrases.Count);
                    at+=16;
                    Require(take*2<=end-at);
                    for(int i=0;i<take;i++){
                        int data=at+U16(bytes,at+i*2);
                        Require(data<=end-2);
                        int info=U16(bytes,data),size=info&32767;
                        Require(data+2+size<=end && (work+=size)<=Max);
                        byte[] raw=new byte[size];Buffer.BlockCopy(bytes,data+2,raw,0,size);
                        phrases.Add(new Phrase{Bytes=raw,Packed=(info&32768)==0});
                    }
                }
            }
            internal void Decode(byte[] data,int at,int end,MemoryStream dst,int depth)
            {
                Require(depth<32);
                ulong bits=0;int remain=0;
                while(at<end || remain>0){
                    while(remain<32 && at<end){bits=(bits<<8)|data[at++];remain+=8;}
                    uint prefix=remain>=32?(uint)(bits>>(remain-32)):(uint)(bits<<(32-remain));
                    uint hint=table[prefix>>24];
                    int width=(int)(hint&31);
                    Require(width>0);
                    uint max=hint>>8;
                    if((hint&128)==0){
                        while(width<=32 && (prefix>>(32-width))<low[width])width++;
                        Require(width<=32);max=high[width];
                    }
                    if(width>remain)break;
                    remain-=width;
                    long id=(long)max-(prefix>>(32-width));
                    Require(id>=0 && id<phrases.Count && ++work<Max*3);
                    var phrase=phrases[(int)id];
                    if(phrase.Packed){
                        Require(!phrase.Expanding);
                        phrase.Expanding=true;
                        using(var inner=new MemoryStream()){
                            Decode(phrase.Bytes,0,phrase.Bytes.Length,inner,depth+1);
                            Require((work+=inner.Length)<Max*3);
                            phrase.Bytes=inner.ToArray();
                        }
                        phrase.Expanding=phrase.Packed=false;
                    }
                    Require(dst.Length+phrase.Bytes.Length<=Max);
                    dst.Write(phrase.Bytes,0,phrase.Bytes.Length);
                }
            }
        }
    }
}
