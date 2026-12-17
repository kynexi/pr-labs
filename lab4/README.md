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