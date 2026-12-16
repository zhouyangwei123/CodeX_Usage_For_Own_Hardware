using System;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using CodexToolsHost.Paper;

internal static class StoryTests
{
    const BindingFlags Flags=BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Public;
    static readonly Type Book=typeof(PaperRender).Assembly.GetType("CodexToolsHost.Paper.AdventureBook",true);
    static string folder;
    static object Open(string filename)
    {return Activator.CreateInstance(Book,Flags,null,new object[]{folder,filename},null);}
    static T Get<T>(object obj,string name){return (T)Book.GetProperty(name,Flags).GetValue(obj,null);}
    static void Press(object b,int btn)
    {
        if(!(bool)Book.GetMethod("Press",Flags).Invoke(b,new object[]{btn}))throw new Exception("closed unexpectedly");
        if(Get<bool>(b,"SaveFailed"))throw new Exception("not saved");
    }
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    public static int Main(string[] args)
    {
        folder=Path.Combine(args[0],"剧本测试-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var finishes=new HashSet<string>();
        var toTest=new Queue<List<int>>();toTest.Enqueue(new List<int>());
        int pages=0,paths=0;
        while(toTest.Count>0)
        {
            var route=toTest.Dequeue();
            object book=Open(null); Book.GetMethod("Restart",Flags).Invoke(book,null);
            foreach(int option in route)
            {
                while(Get<int>(book,"Page")<Get<int>(book,"Count")-1)
                {
                    Check(Get<string>(book,"Left")=="下一页","page order");
                    Press(book,0);pages++;
                }
                if(Get<string>(book,"Left")=="换一项")
                {
                    for(int j=0;j<option;j++)Press(book,0);
                    Press(book,1);
                }else Press(book,option);
            }
            if(Get<bool>(book,"End"))
            {
                string body=Get<string>(book,"Body");
                Check(body.StartsWith("《"),"missing end title");
                finishes.Add(body.Split('》')[0]);paths++;
            }
            else
            {
                int choices=Get<string[]>(book,"Options").Length;
                for(int n=0;n<choices;n++)toTest.Enqueue(new List<int>(route){n});
            }
            Check(route.Count<14,"branch cycle");
            var next=Open(args[1]);
            Check(Get<byte[]>(book,"Pixels").SequenceEqual(Get<byte[]>(next,"Pixels")),"save/load or import mismatch");
            Check(Get<byte[]>(book,"Pixels").Length==5000,"invalid raster");
        }
        Check(finishes.Count==4 && paths>100,"missing paths");
        Console.WriteLine("PASS native Ink paths="+paths+" endings="+finishes.Count+" page turns="+pages+" saved/imported");
        var preview=Open(null);
        Book.GetMethod("Restart",Flags).Invoke(preview,null);
        for(int j=0;j<6;j++){
            var pixels=Get<byte[]>(preview,"Pixels");
            using(Bitmap frame=PaperRender.Preview(pixels))frame.Save(Path.Combine(args[0],"story-"+j+".png"),ImageFormat.Png);
            File.WriteAllBytes(Path.Combine(args[0],"story-"+j+".bin"),pixels);
            Press(preview,0);
        }
        string save=Directory.GetFiles(folder,"*.sav").Single();
        var last=Get<byte[]>(preview,"Pixels");
        Press(preview,0);
        File.WriteAllText(save,"{damaged");
        Check(last.SequenceEqual(Get<byte[]>(Open(null),"Pixels")),"could not restore previous page");
        string custom=Path.Combine(folder,"长选项.ink.json");
        File.WriteAllText(custom,File.ReadAllText(args[1]).Replace("看看车票",new string('看',125)));
        var imported=Open(custom);
        Press(imported,0);
        Check(Get<string>(imported,"Right")=="继续看","long choice truncated");
        Press(imported,1);
        Check(Get<byte[]>(imported,"Pixels").SequenceEqual(Get<byte[]>(Open(custom),"Pixels")),"choice page not saved");
        for(int i=0;i<8 && Get<string>(imported,"Right")=="继续看";i++)Press(imported,1);
        Check(Get<string>(imported,"Right")=="确认选择","choice cannot be accepted");
        Press(imported,1);
        Check(Get<string>(imported,"Body").Contains("车票背面"),"wrong long choice destination");
        Console.WriteLine("PASS corrupt save fallback and imported multi-page choice");
        return 0;
    }
}
