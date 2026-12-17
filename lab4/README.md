# Lab 4: A Message Broker (C#)

A publish/subscribe message broker over HTTP, built on `HttpListener`. Three console programs:

```
lab4/csharp/
  Broker/      receives messages, queues them and delivers them to subscribers
  Publisher/   sends every line you type to one topic
  Subscriber/  shows the messages of one topic as they arrive
```

Publishers and subscribers only know the address of the broker, never each other.

## Build

Needs the .NET SDK 8 or newer. From `lab4/csharp`:

```bash
dotnet build Broker
dotnet build Publisher
dotnet build Subscriber
```

## Run

Each program in its own terminal, from the repository root (the folder with `tokens.json`), the broker first:

```bash
dotnet run --project lab4/csharp/Broker
dotnet run --project lab4/csharp/Subscriber -- http://localhost:5050 grades
dotnet run --project lab4/csharp/Publisher -- http://localhost:5050 grades ana abc123
```

After `--` come the broker's address and the topic; the publisher also takes your name and your token.
Any number of publishers and subscribers can run at the same time.

The broker listens on every address of the computer, so on Windows it needs a one-time permission.
In PowerShell **as administrator**:

```powershell
netsh http add urlacl url=http://+:5050/ user=Everyone
```

## Tokens

Only publishing needs a token, sent as `Authorization: Bearer <token>`. The broker reads them at startup
from `tokens.json`, each with the publisher's name and the topics it may publish to:

```json
[
  { "token": "abc123", "name": "ana", "topics": ["grades", "news"] },
  { "token": "xyz789", "name": "ion", "topics": ["news"] }
]
```

These are practice values. The broker looks for `tokens.json` and keeps `messages.json` in the folder
you start it from (the repository root). Without `tokens.json` every publish is refused.

## Two computers

1. On the broker's computer, allow the port through the firewall (administrator PowerShell):

   ```powershell
   New-NetFirewallRule -DisplayName "Lab4 broker" -Direction Inbound -Protocol TCP -LocalPort 5050 -Action Allow -Profile Private
   ```

2. Find that computer's IPv4 address with `ipconfig`.
3. On the other computer, use it instead of `localhost`, for example `http://192.168.1.20:5050`.

Both computers must be on the same network, marked as Private. Anyone on
that network can subscribe, and tokens travel unencrypted (plain HTTP). Remove the rule afterwards:

```powershell
Remove-NetFirewallRule -DisplayName "Lab4 broker"
```

## API

| Request | What it does | Answer |
|---|---|---|
| `POST /topics/{topic}/messages` | queues a message; body `{"sender":"ana","body":"hello"}` | `202 Accepted` and the message with `id`, `topic`, `time` |
| `GET /topics/{topic}/stream` | new messages of the topic, one JSON object per line | `200 OK`, stays open |
| `GET /topics` | the topics and how many messages each received, like `{"grades":3}` | `200 OK` |

Errors: `400` (body is not JSON, or `sender` or `body` is missing), `404` (unknown path),
`405` (wrong method on the `messages` path), `401` with `WWW-Authenticate: Bearer` (no token or an
unknown one), `403` (the token does not allow this topic).

## Restarts

Every accepted message is saved to `messages.json` before the broker answers. The broker writes
`messages.tmp` first and then renames it over the old file, so being killed during a write never leaves a
half-written file. At startup it loads the messages, and the ids continue where they stopped.

## How it works

When a publisher sends a message it does a POST request to the broker. That includes a topic in the request itself, and a 
message with sender - or username - and body - the message itself.

In Broker the message from the publisher gets checked - did the publisher send the right request, correct text (is it empty?)
and it sends back the according HTTP code. The broker assigns ids and time to each request. And sends the approapriate response to Publishers - so that they don't wait.

Broker also uses a thread pool - that is for concurrent working - multiple publishers - multiple subscribers.
We are using a queue in Broker for a backlog of what needs to be sent. When a message arrives multiple publishers can add a message - the queue orders them.
Eventually the delivery worker goes through the queue and send each message one by one. 
That is why we need the locks - otherwise workers could work at the same time, overridding the same work, creating race conditions, and get the order in messages, and the wrong count in them on GET /topics.
idLock makes sure that two publishers never get the same id, and that messages enter the queue in order.
The subscribers lock stops a new subscriber being added while writing to subscribers.

Lastly, the broker notices that a subscriber has left when he gets an error when trying to write to them.
It removes them and logs that process.

# Part 2: gRPC

The same broker, topics, messages, ids, saving and tokens, but the programs talk gRPC. There is no HTTP API.

```
lab4/grpc/
  broker.proto    the contract: Publish, Subscribe, ListTopics and their messages
  GrpcBroker/     the broker (ASP.NET Core, Grpc.AspNetCore), port 5060
  GrpcPublisher/  sends every line you type
  GrpcSubscriber/ shows the messages of one topic as they arrive
```

C# code for the server and the clients is generated from `broker.proto` when you build (Grpc.Tools, Google.Protobuf).

## Build and run

Needs the .NET SDK 8 or newer. Each program in its own terminal, from the repository root
(the folder with `tokens.json`), the broker first:

```bash
dotnet run --project lab4/grpc/GrpcBroker
dotnet run --project lab4/grpc/GrpcSubscriber -- http://localhost:5060 grades
dotnet run --project lab4/grpc/GrpcPublisher -- http://localhost:5060 grades ana abc123
```

The publisher takes the broker's address, the topic, your name and your token. The subscriber takes the
address and the topic. For two computers, open port 5060 in the firewall (same rule as in Part 1, with
`-LocalPort 5060`) and use the broker computer's IP address.

## The calls

| Call | Kind | What it does |
|---|---|---|
| `Publish` | one request, one answer | queues a message, answers with its id |
| `Subscribe` | one request, a stream of answers | the messages of a topic, as they arrive, for as long as the stream is open |
| `ListTopics` | one request, one answer | the topics and how many messages each received |

Errors are gRPC status codes: `InvalidArgument` (topic, sender or body is empty), `Unauthenticated`
(no token or an unknown one), `PermissionDenied` (the token does not allow this topic).

## Tokens and restarts

The token goes in the metadata `authorization: Bearer <token>`. The broker reads `tokens.json`
(the same file as in Part 1) at startup. Every accepted message is saved to `grpc-messages.json` (one
JSON object per line) through `grpc-messages.tmp` and a rename, and loaded again at startup, so the
ids continue after a restart.

## How it works

`broker.proto` is the contract: it names the calls and the messages, and the C# code for the network part is
generated from it. gRPC handles reading the requests, the status codes and keeping a stream open. What the
broker does is the same as in the HTTP version.

**Publish.** The broker checks the token (`Unauthenticated`, `PermissionDenied`), then checks that topic, sender
and body are not empty (`InvalidArgument`). Then, inside `idLock`, it gives the message its id, saves it to
disk and puts it in the queue, and answers with the id at once. The lock makes sure that two publishers never
get the same id and that messages enter the queue in the order of their ids. The fields of the broker are
`static` because gRPC creates a new `BrokerService` object for every call, and all calls must share the same
notebook, queue and list.

**Delivery.** One delivery worker takes the messages out of the queue one by one. It does not write to the
subscribers directly: each subscriber has its own mailbox (a `Channel<Message>`), and the worker drops a copy
of the message into the mailbox of every subscriber of that topic. A slow subscriber only slows its own mailbox.
The `subscribers` lock stops a subscriber being added or removed while the worker goes through the list.

**Subscribe.** A gRPC call lasts as long as its method runs, so `Subscribe` does not return. It loops, waiting at
that subscriber's mailbox, and sends every message that arrives down the open stream. When the subscriber
disconnects, the cancellation token ends the loop and the `finally` block runs, however the call ended: it removes
the subscriber from the list and logs it. Without it, the mailbox would stay in the list and keep filling up.
