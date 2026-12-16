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
    static byte[] Render(object b,int page){
        return (byte[])typeof(PaperRender).GetMethod("BookPage",flags|BindingFlags.Static).Invoke(null,
            new object[]{Call(b,"Text",page),page,Field(b,"Pages")});
    }
    static byte[] Cmd(PaperClient client,int op,int slot,byte[] payload=null){
        return (byte[])Call(client,"CardCommand",op,slot,payload,0);
    }
    static void Select(PaperClient client,int slot,object book,int page){
        var head=(byte[])Field(book,"Header");
        var query=Cmd(client,0,slot);
        Check(query[4]==0 && head.SequenceEqual(query.Skip(6).Take(48)),"lost title");
        var data=head.Take(40).Concat(query.Skip(54).Take(4)).Concat(BitConverter.GetBytes(page+2)).ToArray();
        Cmd(client,6,slot,data);
        Check(Frame().SequenceEqual(Render(book,page)),"firmware differs from preview after jump");
    }
    public static int Main(string[] args){
        try{
            var folder=Path.Combine(args[0],"电子书测试-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var t=typeof(PaperClient).Assembly.GetType("CodexToolsHost.Paper.ReaderBook");
            var first=File.ReadAllText(args[1]);
            var gb=Path.Combine(folder,"中文编码.txt");
            File.WriteAllText(gb,first,Encoding.GetEncoding("GB18030"));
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
                    Check(Press(5100).SequenceEqual(Render(b,page)),"reopen after cold boot");
                    Check(Press(1700).SequenceEqual(Render(b,page-1)),"B previous after reboot");
                    Console.WriteLine("PASS "+Path.GetExtension(path)+" import, matching firmware glyphs, bookmark, chapter, A/B boundaries");
                    i++;
                }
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
                var info=Cmd(client,0,0);
                var stale=info.Skip(6).Take(40).Concat(info.Skip(54).Take(4)).Concat(BitConverter.GetBytes(2)).ToArray();
                Press(100);
                bool rejected=false;
                try{Cmd(client,6,0,stale);}catch(TargetInvocationException e){rejected=e.GetBaseException() is IOException;}
                Check(rejected,"stale chapter command accepted");
                Console.WriteLine("PASS four titles, independent bookmarks, encodings and stale command guard");
            }
            return 0;
        }catch(Exception e){Console.WriteLine(e.GetBaseException());return 1;}
    }
}
