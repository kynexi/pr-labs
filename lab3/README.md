# Lab 3 — A Local Network Chat (C#)

A serverless chat over UDP: every running copy is a peer. Only the `Socket` class is used (no `UdpClient`).

```
lab3/
  csharp/
    Program.cs    reads the command line
    Chat.cs       the sockets, who is online, the commands
    Message.cs    the datagram format and its validation
    Crypto.cs     key derivation and encryption of private messages
  tests/          automatic test with several peers on one computer
  report/         answers to the defense and control questions
```

## Build and run

Needs the .NET SDK 8 or newer. From `lab3/csharp`:

```bash
dotnet build -c Release

dotnet bin/Release/net8.0/lab3.dll --name Ana   --port 5060 --pass "our passphrase"
dotnet bin/Release/net8.0/lab3.dll --name Ion   --port 5060 --pass "our passphrase"
dotnet bin/Release/net8.0/lab3.dll --name Maria --port 5060 --pass "our passphrase"
```

Run each in its own terminal window. All peers of one chat use the same port and passphrase.

| Command | What it does |
|---|---|
| `text` | sends `text` to everybody |
| `/msg name text` | sends `text` to `name` only, encrypted |
| `/users` | shows who is online, with their endpoints |
| `/quit` | leaves the chat |

Each peer writes `chat-<name>-<process id>.log` in the folder it was started from: one line per datagram
sent, received or dropped (time, endpoint, kind, size, and the reason of a drop).

### Several computers

- All computers must be in the same network. Many Wi-Fi networks block multicast: use a phone hotspot.
- Windows: allow `dotnet` in the firewall when asked, for **private and public** networks (or set the network
  to private). Otherwise the others are not heard.
- With virtual adapters (VPN, WSL, Hyper-V, VirtualBox) the system may pick the wrong one. Give the address of
  the Wi-Fi adapter (see `ipconfig` / `ifconfig`): `--iface 192.168.43.12`. Peers on one computer must all use
  the same `--iface`.

## Protocol

One datagram = one message = one JSON object, at most 8192 bytes.

```json
{"type":"msg","id":"9c1e...","name":"Ana","text":"hello everyone"}
{"type":"private","id":"9c1e...","name":"Ana","nonce":"base64","data":"base64"}
```

| `type` | Sent to | Meaning |
|---|---|---|
| `join` | group | a new peer asks to join with this name |
| `taken` | one peer | "that name is mine" |
| `hello` | one peer | "I am online" (answer to `join`) |
| `alive` | group | "I joined", then every 5 s "I am still here" |
| `leave` | group | goodbye |
| `msg` | group | general channel, `text` |
| `private` | one peer | `nonce` and `data` (encrypted text + 16-byte tag) |

- Group: multicast `239.255.42.99`, port = the port of the chat.
- `id`: 32 random hex characters, new at every start. `name`: 1–32 letters, digits, `-`, `_`; not case-sensitive.
- `text`: 1–500 characters, no control characters.
- Encryption: key = PBKDF2-HMAC-SHA256(passphrase, salt `pr-labs/lab3 chat key`, 600 000 iterations, 32 bytes);
  AES-256-GCM, 12-byte random nonce, `data` = ciphertext followed by the tag; associated data = UTF-8 of
  `<sender id>|<sender name>|<receiver id>`.

A chat written by someone else must follow these rules to talk to this one (bonus).

## Tests

From `lab3`, after building:

```bash
python tests/test_chat.py        # takes about 40 s, ends with ALL OK
```

It starts several peers on this computer and checks joining, duplicate names, the general channel, private
messages, a wrong passphrase, bad datagrams, `/quit` and a killed peer. It does not check two computers.

## Demo at the defense

1. **Task 1:** three peers on two computers; type in each. Every line appears once everywhere.
2. **Task 2:** `/users`; start a second `Ana` (refused); `/quit` one peer (announced at once); close another's
   window (announced after 10–15 s).
3. **Task 3:** with two peers on one computer, `/msg Ion hi`: only Ion shows it, and only Ion's log has a
   received `private` line. `/msg Nobody hi` gives an error.
4. **Task 4:** start a peer with another `--pass`; a message to it is dropped ("cannot decrypt"). Show the
   `data` field in Wireshark (filter `udp.port == 5060`): the text is unreadable. On one computer, capture on
   the loopback adapter.

## How the code works

### `Program.cs` — the command line

Reads `--name`, `--port`, `--pass` and the optional `--iface`, checks them, and starts the chat. It sets the
console to Unicode so that `ă`, `ș`, `ț` work on Windows.

### `Message.cs` — datagrams

- The `Message` record is the JSON object; `ToBytes` serializes it. The relaxed encoder keeps `ă` as 2 bytes.
- `Parse` returns the message, or `null` and why it is dropped: longer than 8192 bytes, not JSON, a missing
  field, a bad id or name, an unknown type, or a bad text. Everything from the network is checked here.
- `IsValidName`, `IsValidText`: the limits. Characters are counted as Unicode characters, so an emoji is one.
  Control characters are refused, so nobody can send escape codes to your console.

### `Crypto.cs` — private messages

- The constructor derives the key once, at start.
- `Encrypt` makes a new random nonce and returns it with the ciphertext + tag.
- `Decrypt` returns `null` if the tag does not match: wrong passphrase, or a changed message.

### `Chat.cs` — the peer

**Two sockets**

- `_shared`: bound to `0.0.0.0:<chat port>` with `ReuseAddress`, member of the multicast group. It receives
  what is sent to everybody. Every peer on the computer gets its own copy.
- `_own`: bound to `0.0.0.0:<free port>`. **Everything is sent from it.** So the sender endpoint of any datagram
  is a port that only the sender has; answers and private messages go there.

**Threads:** the main thread reads the keyboard; two threads run `ReceiveLoop` (one per socket); one runs
`Heartbeat`. Shared data (`_peers`, `_joined`, `_quitting`) is used inside `lock (_lock)`.

**Methods**

- `Run`: starts receiving; sends `join`; waits 1 s for `taken` (then exits); otherwise marks itself joined,
  sends `alive`, shows the users, starts the heartbeat and reads lines. `/quit` or end of input → `Quit`.
- `Command`: a line without `/` is sent to the group; `/users`, `/msg`; anything else shows the help.
- `SendPrivate`: finds the peer by name, encrypts, sends to its endpoint.
- `ReceiveLoop`: `ReceiveFrom` into a 64 KB buffer → `Message.Parse` → `Handle` → log `RECEIVED` or `DROPPED`.
  Errors are caught, so no datagram can stop the chat. (Windows raises `ConnectionReset` on a UDP socket after
  a datagram reached a closed port.)
- `Handle`: first our own datagrams (recognised by `id`; only the general message is shown); then updates
  `LastSeen`; then acts on the type.
- `AddPeer`: adds a peer when its `hello` or `alive` arrives and announces it. A `join` alone adds nobody, so a
  refused peer is never announced.
- `GiveUp`: our name is in use: stop joining, or leave if already in.
- `Heartbeat`: every 500 ms; sends `alive` every 5 s; removes peers silent for more than 15 s.
- `Quit`: sends `leave` under the lock (no `alive` can follow it) and closes the sockets.
- `Send`: one `SendTo` per message, logged. `Log`: one line per datagram.

**Limits** are constants at the top of `Chat.cs` (`JoinWaitMs`, `HeartbeatMs`, `TimeoutMs`) and `Message.cs`
(`MaxText`, `MaxName`, `MaxDatagram`).

## Known limits

- No acknowledgements: a lost datagram is lost.
- A message that arrives while you are typing is printed in the middle of your line; keep typing, the input is
  not affected.
- A peer killed and restarted with the same name within 15 s can join, but the others show it only after the
  old entry times out.
- Only private messages are protected. `join`, `leave` and the general channel can be forged by anyone in the
  network, and a captured private datagram can be sent again.
