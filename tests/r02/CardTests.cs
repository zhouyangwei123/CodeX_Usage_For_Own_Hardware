using System;
using System.Linq;
using System.IO;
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
    static string Sync(object job,int policy=0,string id=null){
        string message=(string)Call(job,"Run",policy,id);
        Console.WriteLine(message);return message;
    }
    static byte[] Press(int ms){var pixels=new byte[5000];card_press(ms,pixels);return pixels;}
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static byte[] Page(object book){return (byte[])Get(book,"Pixels");}
    public static int Main(string[] args){
        try{
            var folder=Path.Combine(args[0],"模拟双向同步-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var imported=Path.Combine(folder,"第二本.ink.json");
            File.Copy(args[1],imported);
            card_start();
            using(var client=new PaperClient(new CardTests())){
                var job=New("CardLibrary",folder,client,new Action(delegate{}),new Func<bool>(()=>false));
                Check(Sync(job).Contains("2 部"),"book transfer");
                var radio=New("AdventureBook",folder,null);
                var first=Page(radio);
                var cover=Press(5200);
                Check(!cover.SequenceEqual(Press(100)),"next title");
                Check(Press(830).SequenceEqual(Page(New("AdventureBook",folder,imported))),"imported choice");
                Press(5200);card_start();
                Check(cover.SequenceEqual(Press(5100)) && first.SequenceEqual(Press(820)),"first screen");
                var second=Press(80);
                Check(!first.SequenceEqual(second),"page turn");
                card_start();Press(5200);Check(Press(760).SequenceEqual(second),"resume after power cycle");
                Check(Sync(job).Contains("存档一致"),"pull while still reading on hardware");
                Press(5200);card_start();
                Check(Sync(job).Contains("存档一致"),"pull progress");
                radio=New("AdventureBook",folder,null);
                Check(Page(radio).SequenceEqual(second),"card to PC");
                Call(radio,"Press",0);
                Check(Sync(job).Contains("存档一致"),"push progress");
                card_start();Press(5200);
                Check(Press(820).SequenceEqual(Page(radio)),"PC to card");
                var offline=Press(820);Press(5200);card_start();
                Call(radio,"Press",0);
                var local=Page(radio);
                Check(Sync(job).Contains("两端进度不同"),"missing conflict");
                Check(local.SequenceEqual(Page(New("AdventureBook",folder,null))),"PC overwritten");
                Check(Sync(job,2,(string)Get(radio,"Key")).Contains("存档一致"),"manual resolve");
                Check(offline.SequenceEqual(Page(New("AdventureBook",folder,null))),"choice not applied");
                Console.WriteLine("PASS native offline menu, imported story, reboot, PC/card merge and conflict resolution");
            }
            return 0;
        }catch(Exception e){Console.WriteLine(e.GetBaseException());return 1;}
    }
}
