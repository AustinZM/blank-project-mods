# Serves the mod's out folder with byte ranges, on this computer only.
import http.server, os, re, socketserver
ROOT='C:/Claude Workspace/BP Mod Manager/out'
class H(http.server.BaseHTTPRequestHandler):
    protocol_version='HTTP/1.1'
    def log_message(self,*a): pass
    def do_GET(self):
        p=os.path.join(ROOT,os.path.basename(self.path))
        if not os.path.isfile(p): self.send_error(404); return
        if p.endswith('.parts.json'):   # a release's second and later data files (.bpdata2) come from here too
            d=re.sub(rb'https://github\.com/[^"]*/([^"/]+\.bpdata\d+)',lambda m:b'http://127.0.0.1:8734/'+m[1] if os.path.isfile(os.path.join(ROOT,m[1].decode())) else m[0],open(p,'rb').read())
            self.send_response(200); self.send_header('Content-Length',str(len(d))); self.end_headers(); self.wfile.write(d); return
        size=os.path.getsize(p); a,b=0,size-1
        m=re.match(r'bytes=(\d+)-(\d*)',self.headers.get('Range',''))
        if m: a=int(m[1]); b=int(m[2]) if m[2] else b
        self.send_response(206 if m else 200)
        if m: self.send_header('Content-Range',f'bytes {a}-{b}/{size}')
        self.send_header('Content-Length',str(b-a+1)); self.end_headers()
        with open(p,'rb') as f:
            f.seek(a); n=b-a+1
            while n:
                d=f.read(min(1<<20,n)); 
                if not d: break
                self.wfile.write(d); n-=len(d)
class S(socketserver.ThreadingMixIn,http.server.HTTPServer): daemon_threads=True
S(('127.0.0.1',8734),H).serve_forever()
