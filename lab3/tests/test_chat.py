#!/usr/bin/env python3
"""Checks all four tasks with several peers on this computer. Takes about 40 s.

Build first, then from lab3:   python tests/test_chat.py [--iface LOCAL_IP]
"""
import glob
import json
import os
import socket
import subprocess
import sys
import tempfile
import threading
import time

DLL = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "csharp", "bin", "Release", "net8.0", "lab3.dll"))
PORT = 47123
GROUP = "239.255.42.99"
EXTRA = sys.argv[1:]
LOGS = tempfile.mkdtemp(prefix="lab3-test-")
peers, failed = [], []


class Peer:
    def __init__(self, name, passphrase="secret"):
        self.lines = []
        self.p = subprocess.Popen(
            ["dotnet", DLL, "--name", name, "--port", str(PORT), "--pass", passphrase, *EXTRA],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
            cwd=LOGS, text=True, encoding="utf-8")
        peers.append(self)
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        for line in self.p.stdout:
            self.lines.append(line.rstrip("\n"))

    def type(self, line):
        self.p.stdin.write(line + "\n")
        self.p.stdin.flush()

    def count(self, part):
        return sum(part in line for line in self.lines)

    def wait(self, part, seconds=3.0):
        end = time.time() + seconds
        while time.time() < end:
            if self.count(part):
                return True
            time.sleep(0.05)
        return False

    def log(self):
        with open(glob.glob(os.path.join(LOGS, f"chat-*-{self.p.pid}.log"))[0], encoding="utf-8") as f:
            return f.read()


def check(what, ok):
    print(("ok    " if ok else "FAIL  ") + what)
    if not ok:
        failed.append(what)


def run():
    ana, ion = Peer("Ana"), Peer("Ion")
    ana.wait("you joined", 10), ion.wait("you joined", 10)
    maria = Peer("Maria")
    check("a new peer joins", maria.wait("you joined", 10))
    everyone = [ana, ion, maria]

    print("-- task 2")
    check("the new peer knows the others at once", maria.count("  Ana  ") == 1 and maria.count("  Ion  ") == 1)
    check("the others see it join", ana.wait("* Maria joined") and ion.wait("* Maria joined"))
    twin = Peer("ana")
    check("a name in use is refused", twin.wait("already in use", 10) and twin.p.wait(5) == 1)
    check("the refused peer is not announced", ion.count("* ana joined") == 0)
    a, b = Peer("Dan"), Peer("Dan")
    time.sleep(3)
    check("two equal names at the same moment: exactly one stays", [a.p.poll(), b.p.poll()].count(None) == 1)
    (a if a.p.poll() is None else b).type("/quit")
    check("/quit is announced", ana.wait("* Dan left"))

    print("-- task 1")
    ion.type("hello everyone")
    check("everybody gets the general channel",
          all(p.wait("[general] Ion: hello everyone") for p in everyone))
    time.sleep(0.5)
    check("each shows it exactly once", all(p.count("hello everyone") == 1 for p in everyone))
    ion.type("x" * 500)
    check("500 characters are accepted", ana.wait("x" * 500))
    ion.type("y" * 501)
    check("501 characters are refused", ion.wait("! not sent"))

    print("-- tasks 3 and 4")
    ana.type("/msg Ion see you at five")
    check("the private message reaches Ion", ion.wait("[private] Ana: see you at five"))
    maria.type("/msg Ana to ana only")
    check("it reaches the right one of three on one port", ana.wait("[private] Maria: to ana only"))
    time.sleep(0.5)
    def private_received(p):
        return sum("RECEIVED" in line and " private " in line for line in p.log().splitlines())

    check("nobody else gets either datagram",
          [private_received(p) for p in everyone] == [1, 1, 0])
    ana.type("/msg Nobody hi")
    check("unknown name gets an error", ana.wait("! Nobody is not online"))
    eve = Peer("Eve", "wrong passphrase")
    eve.wait("you joined", 10)
    ana.wait("* Eve joined")
    ana.type("/msg Eve you cannot read this")
    time.sleep(1)
    check("another passphrase cannot read it",
          eve.count("you cannot read this") == 0 and "cannot decrypt" in eve.log())

    print("-- bad datagrams")
    ana.type("/users")
    ana.wait("  Ion  ")
    ion_ep = next(line.split()[-1] for line in ana.lines if line.startswith("  Ion  "))
    ip, port = ion_ep.rsplit(":", 1)
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    bad = [os.urandom(100), b"", b"null", b"[1]", b"{}", b'{"type":null,"id":"a","name":"b"}',
           b"a" * 20000,
           json.dumps({"type": "msg", "id": "z", "name": "Z", "text": "\u001b[2J"}).encode(),
           json.dumps({"type": "msg", "id": "z", "name": "Z", "text": "z" * 501}).encode(),
           b'{"type":"msg","id":"z","name":"Z","text":"\\ud800"}',
           json.dumps({"type": "private", "id": "z", "name": "Z", "nonce": "AAAA", "data": "AAAA"}).encode()]
    for d in bad:
        s.sendto(d, (ip, int(port)))
        time.sleep(0.05)
    time.sleep(0.5)
    check("bad datagrams are dropped and logged", ion.log().count("DROPPED") >= len(bad) - 1)
    ana.type("still alive")
    check("the chat survives them", ion.wait("[general] Ana: still alive") and ion.p.poll() is None)

    print("-- leaving")
    eve.type("/quit")
    check("goodbye is announced", ana.wait("* Eve left"))
    ana.type("/msg Eve gone?")
    check("no private message to a peer that left", ana.wait("! Eve is not online"))
    maria.p.kill()
    maria.p.wait()
    killed = time.time()
    ana.type("/msg Maria are you there")  # to a closed port: must not break the socket
    time.sleep(0.5)
    ion.type("/msg Ana after the error")
    check("a message to a dead peer breaks nothing", ana.wait("[private] Ion: after the error"))
    check("a killed peer is noticed", ana.wait("* Maria left", 18) and ion.wait("* Maria left", 3))
    took = time.time() - killed
    check(f"after about 15 s without it ({took:.1f} s)", 9 <= took <= 17)
    check("live peers are not timed out", ana.count("* Ion left") == 0 and ion.count("* Ana left") == 0)


try:
    run()
finally:
    for p in peers:
        if p.p.poll() is None:
            p.p.kill()

if failed:
    for p in peers:
        print(f"--- {p.p.args[3]}:", *p.lines[-15:], sep="\n")
print(f"logs in {LOGS}")
print("ALL OK" if not failed else f"{len(failed)} FAILED")
sys.exit(bool(failed))
