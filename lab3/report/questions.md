# Lab 3 — answers to the questions

## Task 1: the general channel

**1. Why bind to 0.0.0.0, and not to the computer's IP address or 127.0.0.1?**
`0.0.0.0` means "every address of this computer", so datagrams are received from every interface. Bound to
`127.0.0.1`, the socket would only get traffic from the same computer. Bound to one IP address, it would miss
the other interfaces, and on Linux and macOS it would also miss multicast and broadcast, because their
destination is the group or broadcast address, not that IP. The IP can also change.

**2. How can several peers on one computer bind the same port? Which receive a general message?**
Each sets `SO_REUSEADDR` (`ReuseAddress`) on the socket before `bind`. Every socket that joined the multicast
group gets its own copy, so all the peers receive it.

**3. Your own message comes back. How is it recognised?**
Multicast loopback is on by default. Every peer has a random `id`, created at start and put in every datagram.
If the `id` is ours, the datagram is ours: a general message is shown (this is the only time we show it), other
types are ignored. The name is not enough, because another peer may try to use the same name.

**4. Why at most 500 characters? What about 100 000?**
So that a message fits in one small datagram. A UDP datagram over IPv4 carries at most 65 507 bytes, so with
100 000 characters `sendto` fails ("message too long"). Our chat refuses it before sending.

## Task 2: who is online

**1. How does a new peer learn who is online, and how long does it take?**
It multicasts `join`; each peer answers at once with a unicast `hello`, which carries its name and id, and
whose sender address is its endpoint. The answers take one round trip (milliseconds on a LAN); the new peer
waits 1 s and then shows the list. A lost `hello` is repaired by the next `alive`, within 5 s.

**2. A peer's process is killed. How and when do the others notice? Why not at once?**
Its `alive` messages stop. 15 s after the last one they remove it, so 10–15 s after the kill. UDP has no
connection: nothing is sent when a process dies, no FIN or RST as in TCP, and silence is the only sign. (If
someone sends to its closed port, an ICMP "port unreachable" may come back, but it is not guaranteed and our
chat does not rely on it.)

**3. Two peers start with the same name at the same moment. What happens?**
Each receives the other's `join` while still joining. They compare ids: the bigger one gives up; the smaller one
answers `taken`. Exactly one joins. If those datagrams are lost and both join, the next `alive` shows the
conflict, and again the bigger id leaves.

## Task 3: private messages

**1. Several peers share the chat port. How does a private message reach the right one?**
It is not sent to the shared port. Each peer has a second socket on its own free port and sends everything from
it. The others remember that sender endpoint, and a private message goes there.

**2. Why not send it to everybody, with the receiver's name inside?**
Every computer would receive it, and only good behaviour of the programs would hide it: anyone could read it. It
would also load every peer with traffic that is not for it.

**3. A private message to a peer that left a second ago?**
If its `leave` arrived, we say it is not online and send nothing. If it was killed (or `leave` was lost), it is
still in the list: the datagram is sent, nobody receives it, and the sender is not told. An ICMP error may come
back; on Windows it appears as `ConnectionReset` on the next receive, which we log and ignore.

**4. How could the sender know that it arrived, and what if not?**
Each private message would get a number and the receiver would answer with an acknowledgement. Without one after
a timeout, the sender resends a few times, then reports "not delivered". The receiver must remember the numbers
to show a message only once, since the acknowledgement itself can be lost. Our chat does not do this.

## Task 4: secure private messages

**1. Why a key-derivation function, and not the bytes of the passphrase?**
AES needs exactly 32 uniformly random-looking bytes; a passphrase has another length and is predictable text.
PBKDF2 produces the right length, mixes in a salt, and is deliberately slow (600 000 iterations), so guessing
passphrases from captured messages is expensive. Our salt is fixed, because all peers must derive the same key.

**2. Which algorithm? Why never reuse a nonce, and where do ours come from?**
AES-256-GCM. It is a counter mode: the same key and nonce give the same key stream, so XOR of two ciphertexts
gives XOR of the two texts, and in GCM a repeated nonce also lets an attacker forge tags. Each nonce is 12
random bytes from the cryptographic generator (`RandomNumberGenerator`); a repeat is practically impossible for
the number of messages in a chat.

**3. Who can read a private message between Ana and Ion? What would let only them?**
Any member who captures the datagram, because all have the same key. Only two readers would need a key only they
share: each peer makes a key pair, they exchange public keys, and derive a pair key with Diffie–Hellman (ECDH).
The public keys must be verified (signed, or fingerprints compared), otherwise someone in the middle can swap them.

**4. Can someone without the passphrase change a message unnoticed? What protects it?**
No. The GCM authentication tag is computed with the key over the ciphertext and the associated data (sender id,
sender name, receiver id). Any change makes decryption fail, and we drop the datagram. It does not stop a replay
of an unchanged datagram.

## Control questions

**1. Which TCP promises does UDP not make? Which did the chat rebuild?**
UDP does not promise delivery, order, no duplicates, a connection (nor notice of its end), flow control or
congestion control. UDP keeps message boundaries and has a checksum. The chat rebuilds only part of the
connection: join and answer, heartbeats and a timeout, goodbye. It does without retransmission, ordering,
duplicate removal and flow control: a chat message is short and rarely lost on a LAN.

**2. Why is one `sendto` one `recvfrom`, while TCP is different? Why no delimiter or length prefix?**
UDP transfers datagrams: each is delivered whole or not at all, and `recvfrom` returns exactly one. TCP is a
byte stream that may split or join what was sent. So the datagram itself marks where our message begins and ends.
(If the buffer is too small the rest is lost, so we use 64 KB.)

**3. How big can a datagram be? Why stay below about 1400 bytes?**
65 535 bytes with headers, so 65 507 of data over IPv4 (some systems set a lower default limit, e.g. macOS
about 9 KB). Ethernet and Wi-Fi carry about 1500 bytes per packet; a bigger datagram is split into IP fragments,
and losing one loses all of it; some networks drop fragments. In our chat 500 Latin characters stay below 1400
bytes in a general message; a private one with many diacritics (base64 adds a third), or hundreds of emoji (12
bytes each in JSON), goes above and is fragmented.

**4. Broadcast and multicast: the difference, which we use, what would change?**
Broadcast reaches every host of the local network, interested or not. Multicast reaches only hosts that joined
the group (switches without IGMP snooping still flood it), and can be routed further if set up; our TTL is the
default 1. We use multicast, `239.255.42.99`. With broadcast we would set `SO_BROADCAST`, send to
`255.255.255.255` (or the subnet broadcast address) and drop the group membership; the rest stays the same.

**5. How many sockets, bound where, and why?**
Two. `0.0.0.0:<chat port>` with `SO_REUSEADDR`, joined to the group: receives what is for everybody, and all
peers know this port in advance. `0.0.0.0:<free port>`: sends everything and receives unicast (`hello`, `taken`,
private), because a datagram to a shared port reaches only one of the sockets.

**6. What does the UDP checksum protect against? Why not enough against deliberate change?**
Against accidental damage of the header and data on the way (it is optional in IPv4). It uses no secret, so
whoever changes the data simply computes a new checksum. That needs a tag made with a key, like GCM's.
