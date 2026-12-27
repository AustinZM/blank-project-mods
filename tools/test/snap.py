import sys,os,hashlib,json
from concurrent.futures import ThreadPoolExecutor
root,out=sys.argv[1:3]
def h(p):
    x=hashlib.sha256()
    with open(p,'rb') as s:
        for b in iter(lambda:s.read(1<<20),b''): x.update(b)
    return x.hexdigest()
fs=[os.path.join(r,f) for r,_,n in os.walk(root) for f in n]
with ThreadPoolExecutor(8) as e: d={os.path.relpath(p,root):v for p,v in zip(fs,e.map(h,fs))}
if os.path.exists(out):
    o=json.load(open(out)); print('same as before' if o==d else ('DIFFERENT', [k for k in set(o)|set(d) if o.get(k)!=d.get(k)][:8]), len(d),'files')
else: json.dump(d,open(out,'w')); print('snapshot',len(d),'files')
