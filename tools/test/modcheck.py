# Every file of the installed copy against the package's manifest.
import json,sys,os,hashlib
from concurrent.futures import ThreadPoolExecutor
v=sys.argv[1]; copy=sys.argv[2]+'/Game/'; GV=sys.argv[3] if len(sys.argv)>3 else '1.0.33'
m=json.load(open(f'C:/Claude Workspace/BP Mod Manager/out/BlankProject-MFF-Mod-{v}-game-{GV}.parts.json',encoding='utf-8-sig'))
def ok(f):
    p=copy+f['Path']
    if not os.path.isfile(p): return 'missing '+f['Path']
    h=hashlib.sha256()
    with open(p,'rb') as s:
        for b in iter(lambda:s.read(1<<20),b''): h.update(b)
    if f.get('Sha256') and h.hexdigest()!=f['Sha256']: return 'differs '+f['Path']
files=m['Files']+(m.get('OfficialFiles') or [])
with ThreadPoolExecutor(8) as e: bad=[x for x in e.map(ok,files) if x]
print(len(files),'files,',len(bad),'bad',bad[:5])
