# Lab 2 — A Coffee Shop Server (C#)

One program with three roles: `server`, `client` and `provider`.
Only the `Socket` class is used (no `TcpListener`, `TcpClient` or `NetworkStream`).

```
lab2/csharp/
  Program.cs    picks the role from the command line
  Protocol.cs   cutting the byte stream into messages (LineReader) and sending them
  Server.cs     the server: connections, stock, order queue, workers, provider, alerts
  Client.cs     the client and the provider
```

## Build and run

Needs the .NET SDK 8 or newer. From `lab2/csharp`:

```bash
dotnet build -c Release

dotnet bin/Release/net8.0/lab2.dll server   --port 5050
dotnet bin/Release/net8.0/lab2.dll client   --host 127.0.0.1 --port 5050
dotnet bin/Release/net8.0/lab2.dll provider --host 127.0.0.1 --port 5050
```

Run each in its own terminal window, the server first. (Port 5000 is taken on macOS by AirPlay Receiver, so we use 5050.) The server creates one worker per logical processor.
`--workers N` overrides that, to show more clients than workers with a few terminals.

## Protocol

Every message is one line of UTF-8 text ending with `\n`, at most 256 bytes.
Words are separated by spaces; commands and products are not case-sensitive.

| From | Message | Answer |
|---|---|---|
| anyone | `MENU` | `MENU coffee (4s): 23, tea (3s): 40, croissant (2s): 12` |
| client | `ORDER coffee 1 croissant 2` | `ACCEPTED order 7, ready in 8s` and later `READY order 7`, or `REFUSED not enough croissant (1 left)` |
| provider | `PROVIDER` (sent by the provider program when it connects) | `OK you are the provider`, or `ERROR` if another provider is connected |
| provider | `DELIVER coffee 20 croissant 10` | `DELIVERED 20 coffee, 10 croissant. Stock: ...` |
| server → provider | — | `ALERT low stock: croissant, 4 left` |
| server | anything invalid | `ERROR <what is wrong>` |

Products: `coffee` (4 s), `tea` (3 s), `croissant` (2 s). Quantities: 1 to 1000.

## Tests

`tests/test_server.py` checks all four tasks automatically (25 checks: framing, errors, the last-croissant
race with many clients at once, the provider and alerts, deliveries at the same time as orders, clients that
disconnect or are killed). Start a fresh server, then run it from `lab2/csharp`:

```bash
dotnet bin/Release/net8.0/lab2.dll server --workers 2     # window 1
python3 ../tests/test_server.py                           # window 2, takes ~30 s, ends with ALL OK
```

## Demo at the defense

1. **Task 1:** start the server and one client; `MENU`, then `ORDER croissant 2 tea 1 coffee 1`: `ACCEPTED ... 11s` at once, `READY` 11 s later.
2. **Task 2:** start the server with `--workers 2` and 3–4 clients; each orders. Two orders are prepared at a time, the others wait in the queue (see the server log: "preparing on worker 1/2"). A client can type `MENU` while its order is being prepared.
3. **Task 3:** start a provider; `DELIVER coffee 20`. A client typing `DELIVER coffee 1` gets an error. Order a product down below 5: the provider gets `ALERT` at once. Order it below 5 with no provider connected, then start one: it gets the alert when it connects.
4. **Task 4:** order something big, then close the client window (or Ctrl+C): the server logs the order as cancelled and `MENU` shows the products back. Type nonsense or paste a very long line: `ERROR`, and the other clients keep working. Stop the server: the clients end with "server closed the connection".

## How the code works

### `Program.cs` — choosing the role

Reads the first word of the command line (`server`, `client` or `provider`) and the options `--port`,
`--host` and `--workers`, then starts that role. The server gets `Environment.ProcessorCount` workers
unless `--workers` is given. If the port is busy, it prints a message instead of crashing.

### `Protocol.cs` — messages over a byte stream

TCP sends bytes, not messages: one `Receive` can return half a message or several messages. So every
message ends with `\n`.

- **`LineReader`** reads messages from one socket.
  - `_buffer`, `_pos`, `_len`: the bytes already received but not used yet.
  - `_line`: the message collected so far.
  - `ReadLine(out bool tooLong)`: takes bytes from `_buffer` one by one. A byte that is not `\n` goes into
    `_line`; `\n` ends the message and it is returned as text. When `_buffer` is used up it calls
    `Receive` again, so a message split over two receives is joined, and a second message in the same
    receive stays in `_buffer` for the next call.
    - Returns `null` when `Receive` returns 0: the other side closed the connection.
    - If a message gets longer than `maxLine` (256 bytes on the server) it sets `tooLong = true` once and
      skips the rest of it up to its `\n`, so a client can't make the server use unlimited memory.
    - A broken connection (reset) throws `SocketException`.
- **`SendLine(socket, line)`** adds `\n`, encodes UTF-8 and calls `Send` in a loop until every byte is sent
  (`Send` may send only part of them).

### `Server.cs` — the server

**`Conn`** — one connection (a client or the provider):
- `Socket`, `Endpoint` (`IP:port`, used in the log), `IsProvider`.
- `Gone`: a cancellation token, cancelled when the connection ends; it wakes a worker preparing its order.
- `Orders`: its unfinished orders, used to cancel them when it disconnects.
- `Send(line)`: sends under a lock of this connection, because its own thread, the workers (`READY`) and
  other clients (`ALERT`) may send on the same socket at the same time; without the lock the bytes of two
  messages could mix. If the connection is already gone, the error is ignored; its own thread cleans up.

**`Order`** — `Id`, `Client`, `Items` (product → quantity), `Seconds` (preparation time) and `State`:
`Active`, `Done` or `Cancelled`. The state changes only with `Interlocked.CompareExchange`, so "done by a
worker" and "cancelled by a disconnect" can never both happen.

**`Server`** fields (the shared data):
- `_stock` + `_stockLock`: how many of each product; every read and change is inside `lock (_stockLock)`.
- `_queue`: `BlockingCollection<Order>`, a thread-safe first-in-first-out queue between clients and workers.
- `_provider` + `_providerLock`: the provider connection, or `null`.
- `_lastOrderId`: increased with `Interlocked.Increment`, so two orders never get the same number.

**Methods:**
- `Server(port, workers)`: fills the stock with a random 10..50 of each product.
- `Run()`: starts the worker threads; creates the listening socket (`Socket` → `Bind` → `Listen`); then
  loops on `Accept` and starts one thread per connection (`Serve`).
- `Serve(c)`: the thread of one connection. Turns on keep-alive, then reads messages with `LineReader` and
  passes each to `Handle`. Ends when `ReadLine` returns `null` (closed) or throws (reset). It catches
  every exception, so one connection can never crash the server. At the end it always calls `Disconnect`.
- `Handle(c, line)`: splits the line into words and calls the right command; anything else gets `ERROR`.
- `PlaceOrder(c, parts)` (`ORDER`): checks the input (`ParseItems`); then, **inside the stock lock**,
  checks that every product is in stock and takes them all. Checking and taking in one locked step is what
  stops two clients from getting the last croissant. If something is missing → `REFUSED` with how many are
  left. Otherwise it creates the order, answers `ACCEPTED` at once, then puts it in the queue (in this
  order, so `READY` can't arrive before `ACCEPTED`). If a product fell below 5, it sends the alert.
- `BecomeProvider(c)` (`PROVIDER`): makes this connection the provider, unless another one is already
  connected; then sends the alerts it missed (every product below 5 now).
- `Deliver(c, parts)` (`DELIVER`): only for the provider; adds the products inside the stock lock.
- `Alert(product, left)`: sends `ALERT` to the provider, outside the stock lock so a slow provider never
  blocks the stock; if there is no provider, it only writes the log.
- `Worker()`: each worker thread loops: take the oldest order from the queue (waits while it is empty);
  skip it if it was cancelled; wait the preparation time with `Gone.Token.WaitHandle.WaitOne(time)`, which
  returns early if the client disconnects; then mark it `Done` and send `READY`.
- `Disconnect(c)`: cancels `Gone` (stops a worker preparing its order), marks every unfinished order
  `Cancelled` and puts its products back in the stock (only if a worker didn't finish it at that moment),
  forgets the provider if it was the provider, and closes the socket.
- `ParseItems`: turns `coffee 2 tea 1` into `{coffee: 2, tea: 1}`; errors for a missing quantity, an
  unknown product or a quantity that is not 1..1000; the same product twice is added up.
- `StockText`, `Describe`, `Shorten`: build the text of the menu, of an order, and a short safe copy of bad
  input (control bytes shown as `?`) for error messages and the log.
- `KeepAlive(s)`: turns on TCP keep-alive (10 s idle, a probe every 3 s, 3 probes), so a client whose
  network is gone is noticed in about 20 s instead of hours.
- `Log`: one line per event: time, `[IP:port]` (+ `provider`), message.

### `Client.cs` — the client and the provider

- `Run(host, port, provider)`: creates a socket and connects. Starts a background thread (`Receive`), then
  the main thread reads the keyboard and sends each line with `SendLine`. The provider first sends
  `PROVIDER`. `QUIT` or end of input closes the socket.
- `Receive(socket)`: loops on `LineReader.ReadLine` and prints every message as soon as it arrives, even
  while the user is typing; that is why it needs its own thread (`Console.ReadLine` blocks). When the
  server closes or the connection breaks, it prints a message and ends the program.
