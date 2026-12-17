using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using CodexToolsHost.Paper;
using CodexToolsHost.Protocol;

internal sealed class CardTests:IDeviceLink
{
    [DllImport("ShelfLink.dll",CallingConvention=CallingConvention.Cdecl)]static extern void card_start();
    [DllImport("ShelfLink.dll",CallingConvention=CallingConvention.Cdecl)]static extern int card_send(byte[] p,int n,[Out]byte[] result);
    [DllImport("ShelfLink.dll",CallingConvention=CallingConvention.Cdecl)]static extern void card_press(int ms,[Out]byte[] pixels);
    public bool IsConnected{get{return true;}}
    public string PortName{get{return "mock";}}
    public event Action Connected{add{}remove{}}
    public event Action Disconnected{add{}remove{}}
    public event Action<string> StatusChanged{add{}remove{}}
    public event Action<byte,byte[]> FrameReceived;
    public void Start(){}public void Pause(){}public void Reconnect(){}public void Dispose(){}public void ConfigurePort(string name){}
    public bool Send(byte t,byte[] p){
        if(t!=0x27)throw new Exception("wrong command");
        byte[] r=new byte[128];int n=card_send(p,p.Length,r);
        if(n>0)FrameReceived(0x89,r.Take(n).ToArray());
        return true;
    }
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static object Get(object obj,string name){return obj.GetType().GetProperty(name,flags).GetValue(obj,null);}
    static object New(string name,params object[] args){
        return Activator.CreateInstance(typeof(PaperClient).Assembly.GetType("CodexToolsHost.Paper."+name),flags,null,args,null);
    }
    static object Call(object obj,string name,params object[] args){
        return obj.GetType().GetMethod(name,flags).Invoke(obj,args);
    }
    [DllImport("ShelfLink.dll",CallingConvention=CallingConvention.Cdecl)]static extern void card_frame([Out]byte[] pixels);
    static byte[] Frame(){var raster=new byte[5000];card_frame(raster);return raster;}
    static byte[] Press(int ms){var pixels=new byte[5000];card_press(ms,pixels);return pixels;}
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static object Field(object b,string name){return b.GetType().GetField(name,flags).GetValue(b);}
    static int Start(object b,int page){return (int)Call(b,"StartOf",page);}
    static int Page(object b,int pos){return (int)Call(b,"PageAt",pos);}
    static byte[] Render(object b,int page){
        return (byte[])Call(b,"Render",page,Start(b,page));
    }
    static byte[] At(object b,int pos){
        return (byte[])Call(b,"Render",Page(b,pos),pos);
    }
    static void SetSize(PaperClient client,object book,byte size){
        var key=((byte[])Field(book,"Header")).Skip(4).Take(32).ToArray();
        var old=Cmd(client,0,0,key);
        var ack=Cmd(client,10,0,old.Skip(62).Concat(new byte[]{size}).ToArray());
        var now=Cmd(client,0,0,key);
        Check(ack.Length==7 && ack[5]==size && 16+((now[5]>>2)&3)*2==size,"size not confirmed");
        Call(book,"ApplySize",(int)size);
        Check(old.Skip(6).SequenceEqual(now.Skip(6)) && (old[5]&2)==(now[5]&2),"size changed book or bookmark");
    }
    static void SetWeight(PaperClient client,object book,byte size,byte weight){
        var key=((byte[])Field(book,"Header")).Skip(4).Take(32).ToArray();
        var before=Cmd(client,0,0,key);
        var ack=Cmd(client,10,0,before.Skip(62).Concat(new byte[]{size,weight}).ToArray());
        var after=Cmd(client,0,0,key);
        Check(ack.Length==8 && ack[5]==size && ack[7]==weight && ((after[5]>>4)&3)==weight,"weight not saved");
        Check(before.Skip(6).SequenceEqual(after.Skip(6)) && (before[5]&2)==(after[5]&2),"weight moved bookmark");
        book.GetType().GetField("Weight",flags).SetValue(book,(int)weight);
    }
    static byte[] Cmd(PaperClient client,int op,int slot,byte[] payload=null){
        return (byte[])Call(client,"CardCommand",op,slot,payload,0);
    }
    static void Select(PaperClient client,int slot,object book,int page){
        var head=(byte[])Field(book,"Header");
        var query=Cmd(client,0,slot,head.Skip(4).Take(32).ToArray());
        Check(query[4]==0 && head.SequenceEqual(query.Skip(6).Take(48)),"lost title");
        var data=head.Take(40).Concat(query.Skip(54).Take(4)).Concat(BitConverter.GetBytes(Start(book,page)+2)).ToArray();
        Cmd(client,6,slot,data);
        Check(Frame().SequenceEqual(Render(book,page)),"firmware differs from preview after jump");
    }
    static void TestMigration(Type t,string folder,string source){
        string dir=Path.Combine(folder,"migration"),cache=Path.Combine(folder,"old-cache");
        string originals=Path.Combine(dir,"Books"),shelf=Path.Combine(dir,"R02BOOKS");
        Directory.CreateDirectory(originals);
        string file=Path.Combine(originals,"chapter.txt");
        File.Copy(source,file);
        var scan=New("VolumeIndexer",cache,new Action<string>(delegate{}));
        Call(scan,"Scan",dir,true);
        var built=Directory.GetFiles(shelf,"*.RBK").Single();
        File.Move(built,built+".fixture");
        var previous=t.GetMethod("LegacyImport",flags|BindingFlags.Static).Invoke(null,new object[]{file,cache});
        byte[] old=File.ReadAllBytes((string)Field(previous,"PathOnPc"));
        byte[] card=new byte[old.Length+1488];
        Array.Copy(old,card,48);
        Action<int,int> put=(at,value)=>Array.Copy(BitConverter.GetBytes(value),0,card,at,4);
        put(48,(int)PaperClient.Crc32(old.Take(48).ToArray()));
        Array.Copy(old,0,card,1024,40);put(1064,3);put(1068,3);
        put(1072,(int)PaperClient.Crc32(card.Skip(1024).Take(48).ToArray()));
        Array.Copy(old,48,card,1536,old.Length-48);
        string fileOnCard=Path.Combine(shelf,(string)Get(previous,"CardFile"));
        File.WriteAllBytes(fileOnCard,card);
        string original=(string)Call(previous,"Text",1);
        string ledger=Directory.GetFiles(cache,"*.lst").Single();
        File.WriteAllText(ledger,File.ReadAllText(ledger).Replace("|flow1-","|"));
        scan=New("VolumeIndexer",cache,new Action<string>(delegate{}));
        Call(scan,"Scan",dir,true);
        Check(File.Exists(fileOnCard+".v1") && File.ReadAllBytes(fileOnCard+".v1").SequenceEqual(card),"missing archive");
        byte[] head=File.ReadAllBytes(Directory.GetFiles(shelf,"*.RBK").Single());
        Check(BitConverter.ToUInt32(head,1064)==3,"lost bookmark generation");
        int pos=BitConverter.ToInt32(head,1068)-2;
        string fileOnPC=Path.Combine(cache,BitConverter.ToString(head,4,32).Replace("-","")+".book");
        var book=t.GetMethod("Local",flags|BindingFlags.Static).Invoke(null,new object[]{fileOnPC});
        foreach(int px in new[]{18,20,22}){
            Call(book,"ApplySize",px);
            string visible=(string)Call(book,"ReadText",Page(book,pos),pos);
            Check(visible[0]==original[0],"migration misplaced the first character");
        }
        File.Move(built,built+".removed");
        File.WriteAllText(ledger,File.ReadAllText(ledger).Replace("|flow1-","|"));
        Call(New("VolumeIndexer",cache,new Action<string>(delegate{})),"Scan",dir,true);
        Check(!File.Exists(built),"re-added a removed book");
        Console.WriteLine("PASS legacy bookmark mapping, archived original, removed titles stay off card");
    }
    public static int Main(string[] args){
        try{
            var folder=Path.Combine(args[0],"电子书测试-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var t=typeof(PaperClient).Assembly.GetType("CodexToolsHost.Paper.ReaderBook");
            TestMigration(t,folder,args[1]);
            var first=File.ReadAllText(args[1]);
            var gb=Path.Combine(folder,"中文编码.txt");
            File.WriteAllText(gb,first,Encoding.GetEncoding("GB18030"));
            // A mounted-card fixture, using the same scanner as the tray timer.
            string card=Path.Combine(folder,"Volume"),root=Path.Combine(card,"Books","中文子目录");
            Directory.CreateDirectory(root);
            string cache=Path.Combine(folder,"Cache");
            var scan=New("VolumeIndexer",cache,new Action<string>(delegate{}));
            File.WriteAllText(Path.Combine(card,"config.txt"),"not a book");
            File.Copy(gb,Path.Combine(root,"春天.txt"));
            File.Copy(args[2],Path.Combine(card,"旅行.epub"));
            Call(scan,"Scan",card,false);
            Check((bool)Get(scan,"Waiting") && (int)Get(scan,"Count")==0,"did not wait for stable file");
            File.AppendAllText(Path.Combine(root,"春天.txt"),"abc");
            Call(scan,"Scan",card,false);
            Check((int)Get(scan,"Count")==1,"changed file not deferred");
            Call(scan,"Scan",card,false);
            File.Copy(args[3],Path.Combine(root,"另一本.MOBI"));
            Call(scan,"Scan",card,false);Call(scan,"Scan",card,false);
            Check((int)Get(scan,"Count")==3,"scan did not pick up all three formats");
            string[] indexed=Directory.GetFiles(Path.Combine(card,"R02BOOKS"),"*.RBK");
            Check(indexed.Length==3,"wrong number of indexed books");
            File.WriteAllBytes(Path.Combine(card,"R02BOOKS","ignored.txt"),Encoding.UTF8.GetBytes("hidden"));
            var time=File.GetLastWriteTimeUtc(indexed[0]);
            var again=New("VolumeIndexer",cache,new Action<string>(delegate{}));
            Call(again,"Scan",card,false);Call(again,"Scan",card,false);
            Check((int)Get(again,"Count")==0 && time==File.GetLastWriteTimeUtc(indexed[0]),"unchanged files rebuilt after reconnect");
            Console.WriteLine("PASS mounted folder auto-index, three formats, nested Unicode paths, changing files and repeat scans");
            object[] books=new object[4];card_start();
            using(var client=new PaperClient(new CardTests())){
                int i=0;
                foreach(var path in new string[]{args[1],gb,args[2],args[3]}){
                    object b=t.GetMethod("Import",flags|BindingFlags.Static).Invoke(null,new object[]{path,folder});
                    books[i]=b;
                    Check(((IList)Field(b,"Chapters")).Count>=3,"missing chapter "+path);
                    Check((int)Field(b,"Pages")>3,"pages");
                    Call(client,"UploadBook",i,b,new Action(delegate{}),null);
                    Select(client,i,b,0);
                    Check(Press(1100).SequenceEqual(Render(b,0)),"previous at start");
                    Check(Press(100).SequenceEqual(Render(b,1)),"short next");
                    Check(Press(999).SequenceEqual(Render(b,2)),"999ms next");
                    Check(Press(1000).SequenceEqual(Render(b,1)),"1s previous");
                    Check(Press(2000).SequenceEqual(Render(b,1)),"2s cancel");
                    int end=(int)Field(b,"Pages")-1;
                    Select(client,i,b,end);
                    Check(Press(100).SequenceEqual(Render(b,end)),"next at end");
                    var chapter=((IList)Field(b,"Chapters"))[1];
                    int page=(int)Field(chapter,"Page");
                    Select(client,i,b,page);
                    card_start();
                    var boot=Frame();
                    Check(Press(3499).SequenceEqual(boot),"3499ms must not open a book");
                    Check(Press(3500).SequenceEqual(Render(b,page)),"3500ms reopen after cold boot");
                    Check(Press(3499).SequenceEqual(Render(b,page)),"3499ms must not exit");
                    Check(Press(3500).SequenceEqual(boot),"3500ms exit");
                    Check(Press(3500).SequenceEqual(Render(b,page)),"3500ms reopen");
                    Check(Press(1700).SequenceEqual(Render(b,page-1)),"B previous after reboot");
                    int anchor=Start(b,page-1);
                    var original=(string)Call(b,"Text",page-1);
                    int count=(int)Field(b,"Pages");
                    foreach(byte px in new byte[]{20,22,18}){
                        SetSize(client,b,px);card_start();
                        Check(Press(5100).SequenceEqual(At(b,anchor)),"same first character after size change");
                        int actual=Page(b,anchor);
                        var shown=(string)Call(b,"ReadText",actual,anchor);
                        Check(shown[0]==original[0] && shown.Split('\n').Length<=17-px/2,"bad anchor or row count");
                        if(px>18)Check((int)Field(b,"Pages")>=count,"incorrect page count");
                        byte[] plain=null,medium=null;
                        foreach(byte weight in new byte[]{0,1,2,1}){
                            SetWeight(client,b,px,weight);card_start();
                            var pixels=Press(3500);
                            Check(pixels.SequenceEqual(At(b,anchor)),"weight preview differs from device");
                            if(weight==0)plain=pixels;
                            if(weight==1)medium=pixels;
                            if(weight==2 && i==0 && px==20){
                                Check(!plain.SequenceEqual(medium) && !medium.SequenceEqual(pixels),"weights indistinguishable");
                                for(int k=0;k<5000;k++){
                                    Check((plain[k]&medium[k])==medium[k] && (medium[k]&pixels[k])==pixels[k],"lost a stroke");
                                    if(k>=185*25)Check(plain[k]==pixels[k],"footer weight changed");
                                }
                            }
                        }
                    }
                    Check(Press(80).SequenceEqual(Render(b,page)),"chapter next after reflow");
                    Check(Press(1200).SequenceEqual(Render(b,page-1)),"previous after reflow");
                    Console.WriteLine("PASS "+Path.GetExtension(path)+" import, matching firmware glyphs, bookmark, chapter, A/B boundaries");
                    i++;
                }
                Console.WriteLine("PASS three stroke weights at each size, identical device pixels, stable bookmark and 3.5 second toggle");
                Check(Render(books[0],0).SequenceEqual(Render(books[1],0)),"UTF8 and GB18030 decode differently");
                foreach(string variant in new[]{"raw","huff"}){
                    string path=Path.Combine(args[0],variant+".mobi");
                    var b=t.GetMethod("Import",flags|BindingFlags.Static).Invoke(null,new object[]{path,folder});
                    Check(Render(b,0).SequenceEqual(Render(books[3],0)),variant+" text differs");
                }
                bool encrypted=false;
                try{t.GetMethod("Import",flags|BindingFlags.Static).Invoke(null,new object[]{Path.Combine(args[0],"protected.mobi"),folder});}
                catch(TargetInvocationException e){encrypted=e.GetBaseException() is InvalidDataException;}
                Check(encrypted,"encrypted MOBI must not be read as plain text");
                Console.WriteLine("PASS MOBI uncompressed, PalmDOC and HUFF/CDIC text agree, encrypted input rejected");
                Select(client,0,books[0],2);
                var info=Cmd(client,0,0,((byte[])Field(books[0],"Header")).Skip(4).Take(32).ToArray());
                var stale=info.Skip(6).Take(40).Concat(info.Skip(54).Take(4)).Concat(BitConverter.GetBytes(2)).ToArray();
                Press(100);
                bool rejected=false;
                try{Cmd(client,6,0,stale);}catch(TargetInvocationException e){rejected=e.GetBaseException() is IOException;}
                Check(rejected,"stale chapter command accepted");
                Console.WriteLine("PASS four titles, independent bookmarks, encodings and stale command guard");
                for(int n=4;n<12;n++){
                    string path=Path.Combine(folder,"第"+n+"册.txt");
                    File.WriteAllText(path,first);
                    var b=t.GetMethod("Import",flags|BindingFlags.Static).Invoke(null,new object[]{path,folder});
                    Call(client,"UploadBook",0,b,new Action(delegate{}),null);
                }
                var novel=Path.Combine(folder,"长篇.txt");
                using(var w=new StreamWriter(novel,false,new UTF8Encoding(false))){
                    for(int n=1;n<=10000;n++){
                        w.WriteLine("第"+n+"章 潮声");
                        for(int k=0;k<10;k++)w.WriteLine(new string((char)('一'+n%20),80));
                    }
                }
                var longBook=t.GetMethod("Import",flags|BindingFlags.Static).Invoke(null,new object[]{novel,folder});
                var chapters=(IList)Field(longBook,"Chapters");
                int pages=(int)Field(longBook,"Pages");
                Check(chapters.Count==10000 && pages>65535,"long book split or truncated");
                Console.WriteLine("Long book pages="+pages+" chapters="+chapters.Count+" indexed bytes="+new FileInfo((string)Field(longBook,"PathOnPc")).Length);
                Call(client,"UploadBook",0,longBook,new Action(delegate{}),null);
                int total=0;
                while(Cmd(client,9,0,new byte[]{(byte)(total==0?1:0)})[4]==0 && total<20)total++;
                Check(total==13,"file enumeration: "+total);
                Select(client,0,longBook,65535);
                Check(Press(90).SequenceEqual(Render(longBook,65536)),"16-bit boundary");
                Select(client,0,longBook,pages-1);
                card_start();Check(Press(5100).SequenceEqual(Render(longBook,pages-1)),"last page recovery");
                Check(Press(1050).SequenceEqual(Render(longBook,pages-2)),"previous page near end");
                int pinned=Start(longBook,pages-2);
                SetSize(client,longBook,22);card_start();
                Check(Press(5100).SequenceEqual(At(longBook,pinned)),"large page above 65535");
                int last=(int)Field(longBook,"Pages")-1;
                Select(client,0,longBook,last-1);
                Check(Press(90).SequenceEqual(Render(longBook,last)),"large final page mismatch");
                SetSize(client,longBook,20);
                Select(client,0,longBook,65535);
                Check(Press(90).SequenceEqual(Render(longBook,65536)),"20px page boundary");
                Console.WriteLine("PASS three reflow sizes, same first character, preview pixels and long chapter jumps");
                Console.WriteLine("PASS 13 books, 8000000 body characters, 10000 chapters, page 65536 boundary and cold boot at final page");
            }
            return 0;
        }catch(Exception e){Console.WriteLine(e.GetBaseException());return 1;}
    }
}
