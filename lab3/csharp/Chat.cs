using System.Net;
using System.Net.Sockets;

namespace Lab3;

// Another peer that is online.
public sealed class Peer
{
    public required string Name;
    public required IPEndPoint Endpoint; // its own socket: private messages are sent here
    public long LastSeen;                // Environment.TickCount64, in milliseconds
}

public sealed class Chat
{
    private static readonly IPAddress Group = IPAddress.Parse("239.255.42.99"); // multicast group of the chat
    private const int JoinWaitMs = 1000;    // how long a new peer waits for answers
    private const int HeartbeatMs = 5000;   // how often we say that we are still here
    private const int TimeoutMs = 15000;    // silent for longer than this = gone

    private readonly string _name;
    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly IPEndPoint _everybody; // the group and the port of the chat
    private readonly Crypto _crypto;
    private readonly Socket _shared;        // bound to the chat port, shared by the peers of a computer
    private readonly Socket _own;           // bound to a port only we have; everything is sent from it
    private readonly StreamWriter _log;

    // Shared between threads, protected by _lock:
    private readonly object _lock = new();
    private readonly Dictionary<string, Peer> _peers = new(); // by id
    private bool _joined, _quitting;
    private readonly ManualResetEventSlim _nameTaken = new();

    public Chat(string name, int port, string passphrase, IPAddress iface)
    {
        _name = name;
        _everybody = new IPEndPoint(Group, port);
        _crypto = new Crypto(passphrase);

        // Receives the multicast datagrams. ReuseAddress (before Bind) lets several peers bind the same port.
        _shared = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _shared.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _shared.Bind(new IPEndPoint(IPAddress.Any, port));
        _shared.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                                new MulticastOption(Group, iface));

        // Port 0 = any free port. The others see this port as the sender and answer to it.
        _own = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _own.Bind(new IPEndPoint(IPAddress.Any, 0));
        if (!iface.Equals(IPAddress.Any))
            _own.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, iface.GetAddressBytes());

        // The process id keeps the files of two peers on one computer apart.
        _log = new StreamWriter($"chat-{name}-{Environment.ProcessId}.log") { AutoFlush = true };
    }

    // Joins the chat, then reads the lines of the user until /quit. Returns the exit code.
    public int Run()
    {
        new Thread(() => ReceiveLoop(_shared)) { IsBackground = true }.Start();
        new Thread(() => ReceiveLoop(_own)) { IsBackground = true }.Start();

        // 1. Ask to join and wait: the others answer "hello", the owner of our name answers "taken".
        Send(New(Message.Join), _everybody);
        if (_nameTaken.Wait(JoinWaitMs))
        {
            Console.WriteLine($"the name {_name} is already in use, start with another one");
            return 1;
        }

        // 2. Nobody objected: we are in.
        lock (_lock)
        {
            if (_nameTaken.IsSet) // "taken" arrived just after the wait ended
            {
                Console.WriteLine($"the name {_name} is already in use, start with another one");
                return 1;
            }
            _joined = true;
            Send(New(Message.Alive), _everybody);
            Console.WriteLine($"you joined the chat as {_name}. Commands: /msg name text, /users, /quit");
            ShowUsers();
        }
        new Thread(Heartbeat) { IsBackground = true }.Start();

        // 3. The keyboard. null = the input was closed.
        string? line;
        while ((line = Console.ReadLine()) != null && line.Trim() != "/quit")
            Command(line.Replace('\t', ' '));

        Quit();
        return 0;
    }

    private void Command(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;

        if (!line.StartsWith('/'))
        {
            // We show it when it comes back to us from the group (see Handle).
            if (CheckText(line)) Send(New(Message.General) with { Text = line }, _everybody);
            return;
        }

        string[] parts = line.Split(' ', 3);
        switch (parts[0])
        {
            case "/users":
                lock (_lock) ShowUsers();
                break;
            case "/msg" when parts.Length == 3:
                SendPrivate(parts[1], parts[2]);
                break;
            default:
                Console.WriteLine("! commands: /msg name text, /users, /quit");
                break;
        }
    }

    private static bool CheckText(string text)
    {
        if (Message.IsValidText(text)) return true;
        Console.WriteLine($"! not sent: a message has 1 to {Message.MaxText} characters and no control characters");
        return false;
    }

    private void SendPrivate(string to, string text)
    {
        if (!CheckText(text)) return;
        lock (_lock)
        {
            var (id, peer) = _peers.FirstOrDefault(p => SameName(p.Value.Name, to));
            if (peer == null)
            {
                Console.WriteLine($"! {to} is not online");
                return;
            }
            var (nonce, data) = _crypto.Encrypt(text, Context(_id, _name, id));
            if (Send(New(Message.Private) with { Nonce = nonce, Data = data }, peer.Endpoint))
                Console.WriteLine($"[private] {_name} (to {peer.Name}): {text}");
        }
    }

    // Bound to the encryption: the sender and the receiver can't be changed without being noticed.
    private static string Context(string fromId, string fromName, string toId) => $"{fromId}|{fromName}|{toId}";

    private void ReceiveLoop(Socket socket)
    {
        var buffer = new byte[65536]; // the biggest possible datagram fits, so we see its real size
        while (true)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            try
            {
                int size = socket.ReceiveFrom(buffer, ref from);
                var message = Message.Parse(buffer.AsSpan(0, size), out string error);
                if (message != null)
                    lock (_lock) error = Handle(message, (IPEndPoint)from);

                if (error == "") Log("RECEIVED", from, message!.Type, size);
                else Log("DROPPED", from, message?.Type ?? "?", size, error);
            }
            catch (ObjectDisposedException) { return; } // we closed the socket: /quit
            catch (SocketException e)
            {
                if (_quitting) return;
                // Windows reports here that an earlier datagram of ours reached a closed port
                // (ConnectionReset). The socket still works, so we go on.
                Log("ERROR", from, "-", 0, e.SocketErrorCode.ToString());
            }
            catch (Exception e) // a bad datagram must never stop the chat
            {
                Log("ERROR", from, "-", 0, e.Message);
            }
        }
    }

    // Reacts to a valid message. Returns "" or why it is dropped. Called with _lock held.
    private string Handle(Message m, IPEndPoint from)
    {
        if (_quitting) return "";

        if (m.Id == _id) // our own datagram, back from the group
        {
            if (m.Type == Message.General) Console.WriteLine($"[general] {m.Name}: {m.Text}");
            return "";
        }

        if (_peers.TryGetValue(m.Id, out var sender)) sender.LastSeen = Environment.TickCount64;
        bool myName = SameName(m.Name, _name);

        switch (m.Type)
        {
            case Message.Join:
                if (!myName)
                {
                    if (_joined) Send(New(Message.Hello), from);
                }
                // Two peers joining at the same moment: the bigger id gives up.
                else if (!_joined && string.CompareOrdinal(_id, m.Id) > 0) GiveUp();
                else Send(New(Message.Taken), from);
                break;

            case Message.Taken:
                if (myName) GiveUp();
                break;

            case Message.Hello:
            case Message.Alive:
                // Our name is in use. If we are both already in (a lost datagram), the bigger id leaves.
                if (myName)
                {
                    if (!_joined || string.CompareOrdinal(_id, m.Id) > 0) GiveUp();
                }
                else AddPeer(m, from);
                break;

            case Message.Leave:
                if (_peers.Remove(m.Id, out var gone) && _joined)
                    Console.WriteLine($"* {gone.Name} left the chat");
                break;

            case Message.General:
                Console.WriteLine($"[general] {m.Name}: {m.Text}");
                break;

            case Message.Private:
                string? text = _crypto.Decrypt(m.Nonce!, m.Data!, Context(m.Id, m.Name, _id));
                if (text == null) return "cannot decrypt (other passphrase, or changed on the way)";
                if (!Message.IsValidText(text)) return "bad text";
                Console.WriteLine($"[private] {m.Name}: {text}");
                break;
        }
        return "";
    }

    private void AddPeer(Message m, IPEndPoint from)
    {
        if (_peers.TryGetValue(m.Id, out var known))
        {
            known.Endpoint = from;
            return;
        }
        // The name still belongs to a peer we have not timed out yet: wait until it is gone.
        if (_peers.Values.Any(p => SameName(p.Name, m.Name))) return;

        _peers[m.Id] = new Peer { Name = m.Name, Endpoint = from, LastSeen = Environment.TickCount64 };
        if (_joined) Console.WriteLine($"* {m.Name} joined the chat");
    }

    private void GiveUp()
    {
        if (!_joined)
        {
            _nameTaken.Set(); // Run is waiting for this
            return;
        }
        Console.WriteLine($"the name {_name} is already in use, leaving the chat");
        Send(New(Message.Leave), _everybody);
        Environment.Exit(1); // the main thread is blocked in ReadLine
    }

    // Says "alive" every 5 seconds and forgets the peers that have been silent for 15.
    private void Heartbeat()
    {
        long lastSent = Environment.TickCount64;
        while (true)
        {
            Thread.Sleep(500);
            lock (_lock)
            {
                if (_quitting) return;
                long now = Environment.TickCount64;
                if (now - lastSent >= HeartbeatMs)
                {
                    Send(New(Message.Alive), _everybody);
                    lastSent = now;
                }
                foreach (var (id, peer) in _peers) // removing while enumerating a Dictionary is allowed
                {
                    if (now - peer.LastSeen <= TimeoutMs) continue;
                    _peers.Remove(id);
                    Console.WriteLine($"* {peer.Name} left the chat");
                }
            }
        }
    }

    private void ShowUsers()
    {
        Console.WriteLine($"online ({_peers.Count + 1}):");
        Console.WriteLine($"  {_name} (you)");
        foreach (var peer in _peers.Values.OrderBy(p => p.Name))
            Console.WriteLine($"  {peer.Name}  {peer.Endpoint}");
    }

    private void Quit()
    {
        lock (_lock) // no "alive" can be sent after our "leave"
        {
            _quitting = true;
            Send(New(Message.Leave), _everybody);
        }
        _shared.Close(); // closing also leaves the multicast group
        _own.Close();
    }

    private Message New(string type) => new() { Type = type, Id = _id, Name = _name };

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // One message = one datagram = one SendTo.
    private bool Send(Message message, IPEndPoint to)
    {
        byte[] bytes = message.ToBytes();
        try
        {
            _own.SendTo(bytes, to);
            Log("SENT", to, message.Type, bytes.Length);
            return true;
        }
        catch (SocketException e)
        {
            Log("FAILED", to, message.Type, bytes.Length, e.SocketErrorCode.ToString());
            Console.WriteLine($"! could not send: {e.Message}");
            return false;
        }
    }

    private void Log(string what, EndPoint endpoint, string kind, int size, string reason = "")
    {
        lock (_log)
            _log.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {what,-8} {endpoint,-21} {kind,-7} {size,5} bytes {reason}");
    }
}
