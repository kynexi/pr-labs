# Automatic test of the coffee shop server (Tasks 1-4).
# Start a fresh server first:  dotnet bin/Release/net8.0/lab2.dll server --workers 2
# Then run:                     python3 ../tests/test_server.py [port]
# Takes about 30 s. Each check prints PASS or FAIL.
import socket, time, threading, struct, re, sys
P=int(sys.argv[1]) if len(sys.argv)>1 else 5050
def conn():
    s=socket.create_connection(("127.0.0.1",P)); s.settimeout(30); return s
class C:
    def __init__(s): s.s=conn(); s.buf=b""
    def send(s,x): s.s.sendall(x if isinstance(x,bytes) else (x+"\n").encode())
    def line(s):
        while b"\n" not in s.buf:
            d=s.s.recv(4096)
            if not d: return None
            s.buf+=d
        l,s.buf=s.buf.split(b"\n",1); return l.decode(errors="replace")
    def ask(s,x): s.send(x); return s.line()
def stock(c):
    m=c.ask("MENU"); return {k:int(v) for k,v in re.findall(r"(\w+) \(\d+s\): (\d+)",m)}, m
ok=True
def check(name,cond,info=""):
    global ok; print(("PASS " if cond else "FAIL ")+name, "" if cond else info); ok&=bool(cond)

a=C()
st,m=stock(a); print(m)
check("menu", set(st)=={"coffee","tea","croissant"} and all(10<=v<=50 for v in st.values()), m)
r=a.ask("ORDER croissant 2 tea 1 coffee 1"); check("accepted 11s", r.startswith("ACCEPTED") and "11s" in r, r)
t0=time.time(); r=a.line(); check("ready after ~11s", r.startswith("READY") and 10.5<time.time()-t0<12, (r,time.time()-t0))
st2,_=stock(a); check("stock taken", st2["croissant"]==st["croissant"]-2 and st2["tea"]==st["tea"]-1)
r=a.ask("ORDER coffee 999"); check("refused tells left", r.startswith("REFUSED") and f"coffee ({st2['coffee']} left)" in r, r)
for bad in ["ORDER pizza 1","ORDER coffee 0","ORDER coffee -1","ORDER coffee abc","ORDER coffee","ORDER","DANCE","", "ORDER coffee 1 tea"]:
    r=a.ask(bad); check(f"error {bad!r}", r.startswith("ERROR"), r)
r=a.ask("DELIVER coffee 5"); check("client cannot deliver", r.startswith("ERROR") and "provider" in r, r)
a.send(b"x"*1000+b"\n"); r=a.line(); check("too long", r.startswith("ERROR") and "too long" in r, r)
check("still works after too long", a.ask("MENU").startswith("MENU"))
a.send(bytes(range(256))*3+b"\nMENU\n")
rs=[]
while True:
    r=a.line(); rs.append(r)
    if r.startswith("MENU"): break
check("random bytes (with newlines inside) -> only errors, then server still answers", all(x.startswith("ERROR") for x in rs[:-1]) and len(rs)>1, rs)
a.send(b"\xff\xfe\x00garbage\n"); r=a.line(); check("random bytes 2", r.startswith("ERROR"), r)
a.send(b"ME"); time.sleep(0.3); a.send(b"NU\n"); check("message in two pieces", a.line().startswith("MENU"))
a.send(b"MENU\nMENU\r\n"); check("two messages in one send", a.line().startswith("MENU") and a.line().startswith("MENU"))

# race: many clients order 1 croissant at the same moment
st,_=stock(a); n=st["croissant"]; N=n+15
cs=[C() for _ in range(N)]; bar=threading.Barrier(N); res=[None]*N
def go(i): bar.wait(); res[i]=cs[i].ask("ORDER croissant 1")
th=[threading.Thread(target=go,args=(i,)) for i in range(N)]; [t.start() for t in th]; [t.join() for t in th]
acc=sum(r.startswith("ACCEPTED") for r in res); ref=sum(r.startswith("REFUSED") for r in res)
check(f"last croissant race: {n} in stock, {N} clients", acc==n and ref==N-n, (acc,ref))
st,_=stock(a); check("croissant now 0", st["croissant"]==0, st)

# provider gets the missed alert on connect
p=C(); r=p.ask("PROVIDER"); check("provider ok", r.startswith("OK"), r)
r=p.line(); check("alert on connect", r.startswith("ALERT") and "croissant" in r, r)
p2=C(); r=p2.ask("PROVIDER"); check("second provider refused", r.startswith("ERROR"), r); p2.s.close()
r=p.ask("DELIVER croissant 20 coffee 3"); check("delivered", r.startswith("DELIVERED"), r)
st,_=stock(a); check("delivery added", st["croissant"]==20, st)
# live alert when falling below 5
r=a.ask("ORDER croissant 16"); check("big order", r.startswith("ACCEPTED"), r)
r=p.line(); check("live alert to provider", r.startswith("ALERT") and "croissant, 4 left" in r, r)

# disconnect: orders cancelled (queued and preparing), products back
for c in cs: c.s.close()   # all queued/preparing croissant orders of the race clients
time.sleep(1)
st,_=stock(a); check("race orders cancelled, croissants back", st["croissant"]==4+n, st)
# reset (killed process)
k=C(); r=k.ask("ORDER tea 2"); before,_=stock(a)
k.s.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("ii",1,0)); k.s.close()
time.sleep(1); after,_=stock(a); check("reset -> tea back", after["tea"]==before["tea"]+2, (before,after))
# delivery + orders at the same moment: no lost update
st,_=stock(a); base=st["coffee"]
cl=[C() for _ in range(10)]; bar=threading.Barrier(11)
def o(c): bar.wait(); c.ask("ORDER coffee 1")
th=[threading.Thread(target=o,args=(c,)) for c in cl]+[threading.Thread(target=lambda:(bar.wait(),p.send("DELIVER coffee 100")))]
[t.start() for t in th]; [t.join() for t in th]; time.sleep(0.5)
st,_=stock(a); check("delivery + orders, nothing lost", st["coffee"]==base-10+100, (base,st))
# provider leaves, shop goes on
p.s.close(); time.sleep(0.3); check("shop works without provider", a.ask("MENU").startswith("MENU"))
print("ALL OK" if ok else "SOME FAILED")
