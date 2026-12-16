"""Build compact original-content EPUB/PalmDOC fixtures without external tooling."""
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED
from html import escape
from struct import pack
import sys,re
folder=Path(sys.argv[1])
text=Path(sys.argv[2]).read_text(encoding='utf-8-sig')
parts=re.split('(?m)(?=^第[一二三四五六七八九十]+章)',text)
html=[]
for s in filter(str.strip,parts):
    title,*lines=s.strip().splitlines()
    html.append('<h2>'+escape(title)+'</h2>'+''.join('<p>'+escape(p)+'</p>' for p in lines))
with ZipFile(folder/'fixture.epub','w') as z:
    z.writestr('mimetype','application/epub+zip')
    z.writestr('META-INF/container.xml','<container><rootfiles><rootfile full-path="OPS/body.opf"/></rootfiles></container>')
    parts=[];order=[]
    for i,part in enumerate(html):
        fn='vol%02d.xhtml'%(9-i)
        z.writestr('OPS/'+fn,'<html><body>'+part+'</body></html>',compress_type=ZIP_DEFLATED)
        parts.append('<item id="i%d" href="%s" media-type="application/xhtml+xml"/>'%(i,fn))
        order.append('<itemref idref="i%d"/>'%i)
    z.writestr('OPS/body.opf','<package><metadata><title>EPUB 试读</title></metadata><manifest>'+''.join(reversed(parts))+'</manifest><spine>'+''.join(order)+'</spine></package>')
body=('<html><body>'+''.join(html)+'</body></html>').encode()
def literals(block):
    return b''.join(bytes([len(block[i:i+8])])+block[i:i+8] for i in range(0,len(block),8))
records=[literals(body[i:i+4096]) for i in range(0,len(body),4096)]
h=bytearray(256)
h[:40]=pack('>HHIHHI4sIIIII',2,0,len(body),len(records),4096,0,b'MOBI',232,2,65001,55,6)
records.insert(0,h)
h=bytearray(78);h[60:68]=b'BOOKMOBI';h[76:78]=pack('>H',len(records))
off=78+len(records)*8+2
for i,r in enumerate(records):
    h.extend(pack('>II',off,i));off+=len(r)
(folder/'fixture.mobi').write_bytes(h+b'\0\0'+b''.join(records))

def write_variant(file,compression,payload,extra=(),protected=0):
    head=bytearray(records[0])
    head[0:2]=pack('>H',compression)
    head[8:10]=pack('>H',1)
    head[12:14]=pack('>H',protected)
    if extra: head[112:120]=pack('>II',2,len(extra))
    chunks=[head,payload,*extra]
    palm=bytearray(h[:78]);palm[76:78]=pack('>H',len(chunks))
    at=78+len(chunks)*8+2
    for i,chunk in enumerate(chunks):
        palm.extend(pack('>II',at,i));at+=len(chunk)
    (folder/file).write_bytes(palm+b'\0\0'+b''.join(chunks))
write_variant('raw.mobi',1,body)
write_variant('protected.mobi',1,body,protected=1)
# An 8-bit fixed-width HUFF tree with single-byte literal phrases.
codes=pack('>I',(255<<8)|128|8)*256
tree=b'HUFF'+pack('>IIIII',24,24,1048,0,0)+codes+bytes(256)
dictionary=b'CDIC'+pack('>III',16,256,8)+b''.join(pack('>H',512+3*i) for i in range(256))
dictionary+=b''.join(pack('>HB',0x8001,255-i) for i in range(256))
write_variant('huff.mobi',17480,body,[tree,dictionary])
