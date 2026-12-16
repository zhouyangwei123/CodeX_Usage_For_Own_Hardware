using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CodexToolsHost.Paper
{
    internal sealed partial class BookSource
    {
        internal sealed class Part
        {
            public string Name;
            public StringBuilder Text=new StringBuilder();
        }
        internal string Title, Format;
        internal readonly List<Part> Parts=new List<Part>();
        private long size, expanded;
        private const int Max=256*1024*1024;
        private static readonly Regex Heading=new Regex(
            @"^(?:第[零〇一二两三四五六七八九十百千万亿廿卅壹贰叁肆伍陆柒捌玖拾0-9０-９\s]{1,18}[章节回卷部篇集幕话场]|卷[一二三四五六七八九十0-9]+|序言|楔子|序章|引子|前言|尾声|终章|后记|番外|(?:chapter|part|book)\s+[a-z0-9]+(?:\b|[.:])|prologue\b|epilogue\b)",RegexOptions.IgnoreCase);
        private static string Clean(string s)
        {
            return Regex.Replace((s??"").Replace('\u00a0',' ').Replace("\u00ad","").Replace("\ufeff",""),@"[\s\u200b]+"," ").Trim();
        }
        private void Append(string value,string part,bool separate,bool heading)
        {
            value=Clean(value);
            if(value.Length==0)return;
            if((size+=value.Length)>Max)
                throw new InvalidDataException("解码后文本超出解析内存预算。");
            if(heading || (value.Length<70 && Heading.IsMatch(value))){
                separate=true;part=value;
            }
            if(separate || Parts.Count==0){
                part=Clean(part);
                if(part.Length==0)part=Parts.Count==0?"正文":"第 "+(Parts.Count+1)+" 节";
                Parts.Add(new Part{Name=part.Length<=100?part:part.Substring(0,100)});
            }
            Parts.Last().Text.AppendLine(value);
        }
        private void Plain(string raw)
        {
            using(var input=new StringReader(raw)){
                string line;
                while((line=input.ReadLine())!=null)Append(line,"",false,false);
            }
        }
        // Text only. No browser, external entities, images, style rules or scripts are loaded.
        private void Markup(string html,string label,bool spine=false)
        {
            html=Regex.Replace(html,@"<!--[\s\S]*?-->|<(head|style|script|svg|rt|noscript)\b[^>]*>[\s\S]*?</\1\s*>","",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2));
            html=Regex.Replace(html,@"[\r\n\t]+"," ");
            // Suppress linked chapter lists without dropping body paragraphs with normal links.
            html=Regex.Replace(html,@"<a\b[^>]*\b(?:filepos|href)\s*=[^>]*>(.*?)</a\s*>",m=>{
                string hint=Clean(WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value,"<[^>]*>","")));
                return hint.Length<70 && Heading.IsMatch(hint)?"":m.Value;
            },RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2));
            html=Regex.Replace(html,@"<h([1-6])\b[^>]*>(.*?)</h\1\s*>",m=>{
                string plain=Clean(Regex.Replace(m.Groups[2].Value,"<[^>]*>"," "));
                var tail=Regex.Match(plain,@"\bchapter\s+(?:[0-9]+|[ivxlcdm]+)\.?$",RegexOptions.IgnoreCase);
                if(tail.Success)plain=tail.Value;
                return plain.Length==0?"":"\n\u0001"+plain+"\n";
            },RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2));
            html=Regex.Replace(html,@"</?(?:p|div|br|article|section|li|hr|h[1-6]|tr|blockquote|mbp:pagebreak)\b[^>]*>","\n",RegexOptions.IgnoreCase);
            html=Regex.Replace(html,@"<[^>]{0,8192}>","");
            bool first=true;
            foreach(var raw in html.Split('\n')){
                string line=Clean(WebUtility.HtmlDecode(raw));
                if(line.StartsWith("\u0002",StringComparison.Ordinal)){first=true;label=line.Substring(1);continue;}
                bool isHeader=line.StartsWith("\u0001",StringComparison.Ordinal);
                if(isHeader)line=Clean(line.Substring(1));
                if(line.Length==0)continue;
                Append(line,label,first && (!spine || !html.Contains("\u0001")),isHeader && line.Length<100);
                first=false;
            }
        }
        private static int U16(byte[] a,int i)
        { if(i<0 || i>a.Length-2)throw new InvalidDataException("文件记录不完整。");return (a[i]<<8)+a[i+1]; }
        private static int U32(byte[] a,int i){return (U16(a,i)<<16)|U16(a,i+2);}
        private static string Decode(byte[] raw,int enc=0)
        {
            if(raw.Length>=2 && raw[0]==255 && raw[1]==254)return Encoding.Unicode.GetString(raw);
            if(raw.Length>=2 && raw[0]==254 && raw[1]==255)return Encoding.BigEndianUnicode.GetString(raw);
            if(enc==1252 || enc==936 || enc==950)return Encoding.GetEncoding(enc).GetString(raw);
            try{return new UTF8Encoding(false,true).GetString(raw);}
            catch(DecoderFallbackException){return Encoding.GetEncoding("GB18030",EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetString(raw);}
        }
        private static void PalmText(byte[] bytes,int at,int end,MemoryStream output)
        {
            long start=output.Length;
            while(at<end){
                int ch=bytes[at++];
                if(ch>=1 && ch<=8){
                    if(ch>end-at)throw new InvalidDataException("PalmDOC 字节串不完整。");
                    output.Write(bytes,at,ch);at+=ch;
                }else if(ch<128)output.WriteByte((byte)ch);
                else if(ch>=192){output.WriteByte(32);output.WriteByte((byte)(ch^128));}
                else{
                    if(at>=end)throw new InvalidDataException("PalmDOC 引用不完整。");
                    int pair=(ch<<8)|bytes[at++],distance=(pair>>3)&2047;
                    if(distance==0 || distance>output.Length-start)throw new InvalidDataException("PalmDOC 距离无效。");
                    for(int n=3+(pair&7);n>0;n--)output.WriteByte(output.GetBuffer()[output.Length-distance]);
                }
                if(output.Length>Max)throw new InvalidDataException("MOBI 解压后过大。");
            }
        }
        private void Mobi(byte[] a)
        {
            int records=U16(a,76);
            if(records<2 || 78+8*records>a.Length)throw new InvalidDataException("MOBI 记录目录不完整。");
            int[] pos=new int[records+1];pos[records]=a.Length;
            for(int i=records-1;i>=0;i--){
                pos[i]=U32(a,78+8*i);
                if(pos[i]<78+8*records || pos[i]>pos[i+1])throw new InvalidDataException("MOBI 记录偏移不正确。");
            }
            int h=pos[0],len=pos[1]-h;
            if(len<40 || Encoding.ASCII.GetString(a,h+16,4)!="MOBI")throw new InvalidDataException("未找到 MOBI 文件头。");
            int compression=U16(a,h),textLen=U32(a,h+4),count=U16(a,h+8),header=U32(a,h+20),encoding=U32(a,h+28);
            if(U16(a,h+12)!=0)throw new InvalidDataException("无法导入带 DRM 的 MOBI。");
            if(compression!=1 && compression!=2 && compression!=17480)throw new InvalidDataException("不支持此 MOBI 压缩方式。");
            if(count<=0 || count>=records || header<24 || header>len-16 || textLen<=0 || textLen>Max)
                throw new InvalidDataException("MOBI 正文目录异常或文件过大。");
            if(header>=76){
                int p=U32(a,h+84),n=U32(a,h+88);
                if(n>0 && n<=512 && p>=16 && p<=len-n)Title=Decode(a.Skip(h+p).Take(n).ToArray(),encoding).Trim('\0');
            }
            int flags=header>=228?U16(a,h+242):0;
            var huff=compression==17480?new MobiHuff(a,pos,h):null;
            using(var body=new MemoryStream()){
                for(int i=1;i<=count;i++){
                    int at=pos[i],end=pos[i+1];
                    for(int bits=flags>>1;bits>0;bits>>=1)if((bits&1)!=0){
                        int n=0;
                        for(int j=0;j<4;j++){
                            if(end-at<=j)throw new InvalidDataException("MOBI 尾部不完整。");
                            byte b=a[end-1-j];n|=(b&127)<<(j*7);if((b&128)!=0)break;
                        }
                        if(n<1 || n>end-at)throw new InvalidDataException("MOBI 附加项长度不正确。");
                        end-=n;
                    }
                    if((flags&1)!=0 && end>at)end-=1+(a[end-1]&3);
                    if(end<at)throw new InvalidDataException("MOBI 记录长度无效。");
                    if(compression==1)body.Write(a,at,end-at);
                    else if(compression==2)PalmText(a,at,end,body);
                    else huff.Decode(a,at,end,body,0);
                    if(body.Length>Max)throw new InvalidDataException("MOBI 解压后过大。");
                }
                if(body.Length==0)throw new InvalidDataException("MOBI 没有可阅读的文本。");
                if(body.Length>textLen)body.SetLength(textLen);
                string value=Decode(body.ToArray(),encoding).TrimEnd('\0');
                if(Regex.IsMatch(value,@"<(html|body|p|div|h[1-6])\b",RegexOptions.IgnoreCase))Markup(value,"正文");
                else Plain(value);
            }
        }
        private static XDocument Xml(string text)
        {
            var options=new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=Max};
            using(var x=XmlReader.Create(new StringReader(text),options))return XDocument.Load(x);
        }
        private static string Relative(string path,string href)
        {
            var root=new Uri("https://book.invalid/");
            var uri=new Uri(new Uri(root,path),href);
            if(uri.Host!=root.Host || uri.Scheme!=root.Scheme)throw new InvalidDataException("电子书引用了外部文件。");
            return Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        }
        private void Epub(string file)
        {
            using(var zip=ZipFile.OpenRead(file)){
                if(zip.Entries.Count>500000)throw new InvalidDataException("EPUB 项目过多。");
                Func<string,string> read=path=>{
                    var f=zip.GetEntry(path);
                    if(f==null || f.Length>Max || (expanded+=(int)f.Length)>512L*1024*1024)
                        throw new InvalidDataException("EPUB 缺少正文文件或解压后过大。");
                    using(var stream=f.Open())using(var m=new MemoryStream()){
                        byte[] chunk=new byte[16384];int n;
                        while((n=stream.Read(chunk,0,chunk.Length))>0){
                            if(m.Length+n>f.Length)throw new InvalidDataException("EPUB 资源长度无效。");
                            m.Write(chunk,0,n);
                        }
                        return Decode(m.ToArray()).TrimStart('\ufeff');
                    }
                };
                var root=Xml(read("META-INF/container.xml")).Descendants().FirstOrDefault(e=>e.Name.LocalName=="rootfile");
                if(root==null)throw new InvalidDataException("缺少 EPUB 包目录。");
                string opf=(string)root.Attribute("full-path");
                var package=Xml(read(opf));
                var name=package.Descendants().FirstOrDefault(e=>e.Name.LocalName=="title");
                if(name!=null && Clean(name.Value).Length>0)Title=name.Value;
                var items=package.Descendants().Where(e=>e.Name.LocalName=="item"&&e.Attribute("id")!=null)
                    .ToDictionary(e=>(string)e.Attribute("id"),e=>e);
                var toc=new Dictionary<string,string>();
                foreach(var nav in items.Values.Where(e=>((string)e.Attribute("properties")??"").Split(' ').Contains("nav") || (string)e.Attribute("media-type")=="application/x-dtbncx+xml")){
                    try{
                        string path=Relative(opf,(string)nav.Attribute("href"));
                        var doc=Xml(read(path));
                        foreach(var link in doc.Descendants().Where(e=>e.Name.LocalName=="a" || e.Name.LocalName=="content")){
                            string href=(string)link.Attribute("href")??(string)link.Attribute("src");
                            if(String.IsNullOrEmpty(href)||href.Contains(":"))continue;
                            var ns=link.Parent.Elements().FirstOrDefault(e=>e.Name.LocalName=="navLabel");
                            string title=Clean(ns!=null?ns.Value:link.Value);
                            string id=Relative(path,href);
                            if(href.IndexOf('#')>=0)id+=href.Substring(href.IndexOf('#'));
                            if(!toc.ContainsKey(id)&&title.Length>0)toc[id]=title;
                        }
                    }catch(XmlException){}catch(InvalidDataException){}
                }
                foreach(var e in package.Descendants().Where(t=>t.Name.LocalName=="itemref")){
                    XElement item;
                    if((string)e.Attribute("linear")=="no" || !items.TryGetValue((string)e.Attribute("idref")??"",out item))continue;
                    string kind=(string)item.Attribute("media-type")??"";
                    if(!kind.Contains("html")||((string)item.Attribute("properties")??"").Split(' ').Contains("nav"))continue;
                    string path=Relative(opf,(string)item.Attribute("href")),label;
                    toc.TryGetValue(path,out label);
                    string body=read(path);
                    if(!Regex.IsMatch(body,@"<h[1-6]\b",RegexOptions.IgnoreCase)){
                        body=Regex.Replace(body,@"<[^>]*?\s(?:id|name)\s*=\s*[""']([^""']+)[""'][^>]*>",m=>{
                            string text;
                            if(!toc.TryGetValue(path+"#"+m.Groups[1].Value,out text))return m.Value;
                            return "\n\u0002"+WebUtility.HtmlEncode(text)+"\n"+m.Value;
                        },RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2));
                    }
                    Markup(body,label,true);
                }
            }
        }
        internal static BookSource Read(string path)
        {
            var f=new FileInfo(path);
            if(f.Length<1 || f.Length>512L*1024*1024)throw new InvalidDataException("请选择 512 MiB 以内的非空电子书。");
            var b=new BookSource{Title=Path.GetFileNameWithoutExtension(path),Format=f.Extension.TrimStart('.').ToUpperInvariant()};
            switch(b.Format){
                case "TXT":
                    for(int attempt=0;attempt<2;attempt++){
                        try{
                            Encoding enc=attempt==0?(Encoding)new UTF8Encoding(false,true):
                                Encoding.GetEncoding("GB18030",EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
                            using(var input=new StreamReader(path,enc,true,65536)){
                                string line;
                                while((line=input.ReadLine())!=null)b.Append(line,"",false,false);
                            }
                            break;
                        }catch(DecoderFallbackException){
                            if(attempt!=0)throw;
                            b.Parts.Clear();b.size=0;
                        }
                    }
                    break;
                case "EPUB":b.Epub(path);break;
                case "MOBI":b.Mobi(File.ReadAllBytes(path));break;
                default:throw new InvalidDataException("请选择 EPUB、TXT 或 MOBI。");
            }
            // Some MOBI generators add a second, plain-text TOC. Repeated
            // headings without body text are not additional book chapters.
            var names=new HashSet<string>(b.Parts.Where(x=>x.Text.Length>x.Name.Length+5).Select(x=>x.Name));
            b.Parts.RemoveAll(x=>x.Text.Length<=x.Name.Length+2 && names.Contains(x.Name) && x.Text.ToString().Trim()==x.Name);
            b.Title=Clean(b.Title);
            if(b.Title.Length>100)b.Title=b.Title.Substring(0,100);
            if(b.Parts.Count==0)throw new InvalidDataException("没有可读正文，请检查是否为纯图片或加密电子书。");
            return b;
        }
    }
}
