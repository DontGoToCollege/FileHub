import subprocess,os,zipfile,hashlib,shutil,glob,struct,sys
S=os.environ["TEMP"]+"/filehub-tests"
exe=sys.argv[1]; w=r"G:\Claude-Tests\zip-kill"; shutil.rmtree(w,ignore_errors=True); os.makedirs(w+r"\src\d"); 
def fresh():
    z=zipfile.ZipFile(w+r"\k.zip","w",zipfile.ZIP_DEFLATED)
    for i in range(50): z.writestr(f"f/{i}.txt",os.urandom(300)+b"x"*5000)
    z.close(); 
    for n,t in (("a.txt","aa"),("d\\b.txt","bb")): 
        os.makedirs(os.path.dirname(w+"\\src\\"+n),exist_ok=True); open(w+"\\src\\"+n,"w").write(t)
    return hashlib.sha256(open(w+r"\k.zip","rb").read()).hexdigest()
def inbin(h):
    for f in glob.glob(r"G:\$Recycle.Bin\S-*\$R*.zip"):
        try:
            if hashlib.sha256(open(f,"rb").read()).hexdigest()==h:
                i=f.replace("$R","$I"); 
                return open(i,"rb").read()[28:].decode("utf-16le").rstrip("\0")
        except OSError: pass
for how in ("--stop-at","--cancel-at"):
  for st in ("planned","zip recorded","carried","added","written","checked","planned:2","recorded","before old binned","old binned","replaced","before originals","originals gone"):
    h=fresh()
    r=subprocess.run([exe,"--test",how,st,"--zip","move",w+r"\k.zip","f","both",w+r"\src\a.txt",w+r"\src\d"],capture_output=True)
    z=w+r"\k.zip"; now=hashlib.sha256(open(z,"rb").read()).hexdigest() if os.path.exists(z) else None
    if now==h: zs="old whole"
    elif now: zs=f"new ({len(zipfile.ZipFile(z).namelist())}, bad={zipfile.ZipFile(z).testzip()}), old in bin as {inbin(h)}"
    else: zs=f"none, old in bin as {inbin(h)}"
    src=[p for p in ("a.txt","d\\b.txt") if os.path.exists(w+"\\src\\"+p)]
    parts=glob.glob(w+r"\*.fhpart")
    left=subprocess.run([exe,"--test","--filework-left"],capture_output=True).stdout.decode("utf-8","replace").strip()
    print(how,st,"|",zs,"| originals",src,"| parts",len(parts),"| told:",left.replace(w,"~").replace("\r\n"," / ")[:330])
    for p in parts: os.remove(p)
