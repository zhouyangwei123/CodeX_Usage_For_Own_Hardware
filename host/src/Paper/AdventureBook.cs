using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace CodexToolsHost.Paper
{
    // The stock ink runtime is embedded in the release EXE, loaded only when reading.
    internal sealed class AdventureBook
    {
        private static byte[] Resource(string key)
        {
            using (var source=typeof(AdventureBook).Assembly.GetManifestResourceStream("CodexToolsHost.Ink."+key))
            using (var bytes=new MemoryStream())
            {
                if(source==null)throw new IOException("缺少文字冒险资源。");
                source.CopyTo(bytes);return bytes.ToArray();
            }
        }
        private static readonly Lazy<Type> Ink=new Lazy<Type>(()=>
            Assembly.Load(Resource("Runtime")).GetType("Ink.Runtime.Story",true));
        private static object Get(object target,string prop)
        {return target.GetType().GetProperty(prop).GetValue(target,null);}
        private static object Call(object target,string name,params object[] args)
        {return target.GetType().GetMethod(name,args.Select(a=>a.GetType()).ToArray()).Invoke(target,args);}
        private static readonly JavaScriptSerializer Json=new JavaScriptSerializer {MaxJsonLength=16*1024*1024};
        private readonly string source, save;
        private object story;
        private string text;
        private List<string[]> pages;
        private int page,choice,choicePart;
        private List<string> optionLines;
        internal string Title {get;private set;}
        internal string Body {get{return text;}}
        internal string[] Options {get;private set;}
        internal bool End { get{return Options.Length==0;} }
        internal int Page {get{return page;}}
        internal int Count {get{return pages.Count;}}
        internal string Left {get;private set;}
        internal string Right {get;private set;}
        internal byte[] Pixels {get;private set;}
        internal bool SaveFailed {get;private set;}
        private bool ListMode {get{return Options.Length>2 || Options.Any(x=>PaperRender.StoryWidth(x)>152);}}
        internal sealed class Bookmark
        {
            public string Ink {get;set;}
            public string Text {get;set;}
            public int Page {get;set;}
            public int Choice {get;set;}
            public int ChoicePart {get;set;}
        }
        internal AdventureBook(string folder,string filename)
        {
            byte[] bytes;
            if(filename==null){Title="末班电台";bytes=Resource("Radio");}
            else
            {
                FileInfo info=new FileInfo(filename);
                if(!info.Exists || info.Length>8*1024*1024)throw new InvalidDataException("请选择 8 MiB 以内的 Ink JSON 文件。");
                Title=Path.GetFileNameWithoutExtension(filename);
                if(Title.EndsWith(".ink",StringComparison.OrdinalIgnoreCase))Title=Path.GetFileNameWithoutExtension(Title);
                bytes=File.ReadAllBytes(filename);
            }
            source=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
            using(var sha=SHA256.Create())save=Path.Combine(folder,BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","")+".sav");
            story=Activator.CreateInstance(Ink.Value,source);
            if(File.Exists(save))
            {
                try { Restore(save); }
                catch (Exception)
                {
                    if(!File.Exists(save+".bak"))throw new InvalidDataException("存档无法读取，原存档已保留。");
                    story=Activator.CreateInstance(Ink.Value,source);
                    Restore(save+".bak");
                }
            }
            else Continue();
            Layout();
        }
        private void Restore(string path)
        {
            var state=Json.Deserialize<Bookmark>(File.ReadAllText(path));
            if(state==null || state.Text==null || state.Ink==null)throw new InvalidDataException();
            Call(Get(story,"state"),"LoadJson",state.Ink);
            text=state.Text;page=state.Page;choice=state.Choice;choicePart=state.ChoicePart;
        }
        private void Continue()
        {
            var watch=Stopwatch.StartNew();
            var output=new StringBuilder();
            while((bool)Get(story,"canContinue"))
            {
                do {
                    Call(story,"ContinueAsync",15f);
                    if(watch.ElapsedMilliseconds>1500)throw new InvalidDataException("剧本单次执行过长。");
                } while(!(bool)Get(story,"asyncContinueComplete"));
                output.Append((string)Get(story,"currentText"));
                if(output.Length>65536)throw new InvalidDataException("单段文本过长。");
            }
            text=output.ToString().Trim();page=choice=choicePart=0;
        }
        private void Layout()
        {
            Options=((IEnumerable)Get(story,"currentChoices")).Cast<object>().Select(x=>((string)Get(x,"text")).Trim()).ToArray();
            if(Options.Length>200 || Options.Any(x=>x.Length>240))throw new InvalidDataException("选项超出阅读器限制。");
            choice=Math.Max(0,Math.Min(choice,Options.Length-1));
            var lines=PaperRender.StoryLines(text);
            pages=new List<string[]>();
            for(int offset=0;offset<lines.Count;)
            {
                int remain=lines.Count-offset, groups=(remain+5)/6;
                int n=(remain+groups-1)/groups;
                pages.Add(lines.Skip(offset).Take(n).ToArray());
                offset+=n;
            }
            if(pages.Count==0)pages.Add(new[]{End?"故事完":"请选择"});
            if(ListMode)pages.Add(new string[0]);
            page=Math.Max(0,Math.Min(pages.Count-1,page));Draw();
        }
        private void Draw()
        {
            string[] lines=pages[page];
            if(page<pages.Count-1){Left="下一页";Right=page>0?"上一页":pages.Count>2?"到末页":"暂时合上";}
            else if(End){Left="从头再读";Right="合上故事";}
            else if(ListMode)
            {
                optionLines=PaperRender.StoryLines(Options[choice]);
                int parts=Math.Max(1,(optionLines.Count+4)/5);
                choicePart=Math.Max(0,Math.Min(choicePart,parts-1));
                string heading="选择 "+(choice+1)+"/"+Options.Length;
                if(parts>1)heading+="  "+(choicePart+1)+"/"+parts;
                lines=new[]{heading}.Concat(optionLines.Skip(choicePart*5).Take(5)).ToArray();
                Left=Options.Length==1?"重新看":"换一项";
                Right=choicePart+1<parts?"继续看":"确认选择";
            }
            else {Left=Options[0];Right=Options.Length==2?Options[1]:page>0?"上一页":"暂时合上";}
            Pixels=PaperRender.StoryPage(Title,lines,Left,Right,page+1,pages.Count,End && page==pages.Count-1);
        }
        internal void SaveInitial()
        {
            if(!File.Exists(save))Save();
        }
        private void Save()
        {
            var state=new Bookmark{Ink=(string)Call(Get(story,"state"),"ToJson"),Text=text,Page=page,Choice=choice,ChoicePart=choicePart};
            string next=save+".new";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(save));
                File.WriteAllText(next,Json.Serialize(state),new UTF8Encoding(false));
                if(File.Exists(save)) File.Replace(next,save,save+".bak");else File.Move(next,save);
                SaveFailed=false;
            }
            catch(IOException){SaveFailed=true;}
            catch(UnauthorizedAccessException){SaveFailed=true;}
        }
        internal void Restart()
        {
            story=Activator.CreateInstance(Ink.Value,source);
            Continue();Layout();Save();
        }
        internal bool Press(int button)
        {
            if(page<pages.Count-1)
            {
                if(button==1 && page==0 && pages.Count==2)return false;
                page=button==0?page+1:page==0?pages.Count-1:page-1;
            }
            else if(End){if(button==1)return false;Restart();return true;}
            else if(ListMode && button==0)
            {
                if(Options.Length==1)page=0;
                choice=(choice+1)%Options.Length;choicePart=0;
            }
            else if(ListMode && (choicePart+1)*5<optionLines.Count)choicePart++;
            else if(!ListMode && Options.Length==1 && button==1){if(page==0)return false;page--;}
            else
            {
                Call(story,"ChooseChoiceIndex",ListMode?choice:button);
                Continue();Layout();Save();return true;
            }
            Draw();Save();return true;
        }
    }

    public static partial class PaperRender
    {
        private static char Printable(char c){return HasGlyph(c)?c:'?';}
        internal static int StoryWidth(string text)
        { return text.Sum(c=>GlyphFor(Printable(c)).Width); }
        private static string Fit(string s,int width)
        {
            var result=new StringBuilder();
            foreach(char ch in s){char c=Printable(ch);width-=GlyphFor(c).Width;if(width<0)break;result.Append(c);}
            return result.ToString();
        }
        internal static List<string> StoryLines(string text)
        {
            var lines=new List<string>();
            foreach(var raw in text.Replace("\r","").Split('\n'))
            {
                string line=raw.Trim();
                while(line.Length>0)
                {
                    string part=Fit(line,182);
                    if(part.Length<line.Length && part.Length>1 && "。！？，、：；”」）…".Contains(line[part.Length]))
                        part=part.Substring(0,part.Length-1);
                    lines.Add(part);line=line.Substring(part.Length).TrimStart();
                }
            }
            return lines;
        }
        internal static byte[] StoryPage(string title,string[] lines,string a,string b,int current,int count,bool end)
        {
            var frame=new Canvas();
            frame.Text(Fit(title,115),8,5,bold:true);
            RightMediumText(frame,end?"END":current.ToString(Invariant)+"/"+count,192,7);
            frame.Rule(7,192,26);
            int y=34+(6-lines.Length)*5;
            foreach(var line in lines){frame.Text(line,9,y);y+=19;}
            for(int k=0;k<2;k++)
            {
                y=151+24*k;
                frame.Rule(7,192,y);
                for(int j=0;j<18;j++)frame.Rule(8,27,y+3+j);
                PaperPixelFont.DrawMedium(k==0?"A":"B",14,y+6,frame.WhiteDot);
                frame.Text(Fit(k==0?a:b,156),35,y+4,bold:true);
            }
            return frame.Bytes;
        }
    }
}
