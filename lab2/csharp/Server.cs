using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Lab2;

// One connection (a client or the provider).
public sealed class Conn
{
    public readonly Socket Socket;
    public readonly string Endpoint;
    public readonly CancellationTokenSource Gone = new(); // cancelled when the connection ends
    public readonly List<Order> Orders = new();           // orders not finished yet; lock(Orders) to use
    public bool IsProvider;
    private readonly object _sendLock = new();

    public Conn(Socket socket)
    {
        Socket = socket;
        Endpoint = socket.RemoteEndPoint?.ToString() ?? "?";
    }

    // The client's thread, the workers and other clients' threads (alerts) all send on this socket.
    // The lock keeps their messages from mixing.
    public void Send(string line)
    {
        lock (_sendLock)
        {
            try { Protocol.SendLine(Socket, line); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // connection is gone; its own thread notices and cleans up
            }
        }
    }
}

public sealed class Order
{
    public const int Active = 0, Done = 1, Cancelled = 2;
    public required int Id;
    public required Conn Client;
    public required Dictionary<string, int> Items;
    public required int Seconds;
    public int State = Active; // changed only with Interlocked.CompareExchange, so done/cancelled happens once
}

public sealed class Server
{
    private static readonly Dictionary<string, int> PrepSeconds = new()
    {
        ["coffee"] = 4,
        ["tea"] = 3,
        ["croissant"] = 2,
    };
    private const int LowStock = 5;
    private const int MaxQuantity = 1000;
    private const int MaxMessage = 256; // bytes

    private readonly int _port, _workers;

    // Shared between threads:
    private readonly Dictionary<string, int> _stock = new();        // protected by _stockLock
    private readonly object _stockLock = new();
    private readonly BlockingCollection<Order> _queue = new();      // thread-safe FIFO queue of orders
    private Conn? _provider;                                        // protected by _providerLock
    private readonly object _providerLock = new();
    private int _lastOrderId;                                       // changed with Interlocked

    public Server(int port, int workers)
    {
        _port = port;
        _workers = workers;
        foreach (var product in PrepSeconds.Keys)
            _stock[product] = Random.Shared.Next(10, 51); // 10..50
    }

    public void Run()
    {
        for (int i = 1; i <= _workers; i++)
            new Thread(Worker) { IsBackground = true, Name = $"worker {i}" }.Start();

        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Any, _port));
        listener.Listen(100);
        Log("server", $"listening on port {_port}, {_workers} workers, stock: {StockText()}");

        while (true)
        {
            Socket socket = listener.Accept();
            var conn = new Conn(socket);
            new Thread(() => Serve(conn)) { IsBackground = true }.Start(); // one thread per connection
        }
    }

    // The thread of one connection: read messages and answer them until the connection ends.
    private void Serve(Conn c)
    {
        Log(c, "connected");
        KeepAlive(c.Socket);
        var reader = new LineReader(c.Socket, MaxMessage);
        try
        {
            while (true)
            {
                string? line = reader.ReadLine(out bool tooLong);
                if (line == null) { Log(c, "disconnected"); break; }
                if (tooLong) { Error(c, $"message too long (max {MaxMessage} bytes)"); continue; }
                Handle(c, line);
            }
        }
        catch (SocketException e) { Log(c, $"connection lost ({e.SocketErrorCode})"); }
        catch (Exception e) { Log(c, $"error: {e.Message}"); } // never let one connection crash the server
        finally { Disconnect(c); }
    }

    private void Handle(Conn c, string line)
    {
        string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string command = parts.Length > 0 ? parts[0].ToUpperInvariant() : "";
        switch (command)
        {
            case "MENU": c.Send("MENU " + StockText()); break;
            case "ORDER": PlaceOrder(c, parts); break;
            case "PROVIDER": BecomeProvider(c); break;
            case "DELIVER": Deliver(c, parts); break;
            default:
                Error(c, $"unknown command '{Shorten(line)}'. Commands: MENU, ORDER <product> <quantity> ..., " +
                         "PROVIDER, DELIVER <product> <quantity> ...");
                break;
        }
    }

    // ORDER coffee 1 croissant 2
    private void PlaceOrder(Conn c, string[] parts)
    {
        if (!ParseItems(parts, out var items, out string error)) { Error(c, error); return; }

        var lowAlerts = new List<(string product, int left)>();
        lock (_stockLock) // check and take in one step, so two clients can't both get the last croissant
        {
            var missing = items.Where(i => _stock[i.Key] < i.Value)
                               .Select(i => $"{i.Key} ({_stock[i.Key]} left)").ToList();
            if (missing.Count > 0)
            {
                c.Send("REFUSED not enough " + string.Join(", ", missing));
                Log(c, $"order refused: {Describe(items)}, not enough {string.Join(", ", missing)}");
                return;
            }
            foreach (var (product, quantity) in items)
            {
                bool wasOk = _stock[product] >= LowStock;
                _stock[product] -= quantity;
                if (wasOk && _stock[product] < LowStock) lowAlerts.Add((product, _stock[product]));
            }
        }

        var order = new Order
        {
            Id = Interlocked.Increment(ref _lastOrderId),
            Client = c,
            Items = items,
            Seconds = items.Sum(i => PrepSeconds[i.Key] * i.Value),
        };
        lock (c.Orders) c.Orders.Add(order);
        c.Send($"ACCEPTED order {order.Id}, ready in {order.Seconds}s");
        Log(c, $"order {order.Id} accepted: {Describe(items)}, {order.Seconds}s");
        _queue.Add(order); // after ACCEPTED, so READY can never arrive before it

        foreach (var (product, left) in lowAlerts) Alert(product, left); // sent by this client's thread
    }

    private void BecomeProvider(Conn c)
    {
        bool ok;
        lock (_providerLock)
        {
            ok = _provider == null || _provider == c;
            if (ok) { _provider = c; c.IsProvider = true; }
        }
        if (!ok) { Error(c, "a provider is already connected"); return; }

        c.Send("OK you are the provider");
        Log(c, "is the provider");

        // Alerts it missed while it was not connected. _provider is set before this check,
        // so an order that drops a product after it will see the provider and alert it itself.
        List<(string, int)> low;
        lock (_stockLock) low = _stock.Where(s => s.Value < LowStock).Select(s => (s.Key, s.Value)).ToList();
        foreach (var (product, left) in low) Alert(product, left);
    }

    // DELIVER coffee 20 croissant 10
    private void Deliver(Conn c, string[] parts)
    {
        if (!c.IsProvider) { Error(c, "only the provider can deliver"); return; }
        if (!ParseItems(parts, out var items, out string error)) { Error(c, error); return; }

        lock (_stockLock)
            foreach (var (product, quantity) in items) _stock[product] += quantity;

        c.Send($"DELIVERED {Describe(items)}. Stock: {StockText()}");
        Log(c, $"delivery: {Describe(items)}, stock: {StockText()}");
    }

    private void Alert(string product, int left)
    {
        Conn? provider;
        lock (_providerLock) provider = _provider;
        if (provider == null)
        {
            Log("server", $"low stock: {product} {left} left, provider not connected");
            return;
        }
        provider.Send($"ALERT low stock: {product}, {left} left");
        Log(provider, $"alert sent: {product}, {left} left");
    }

    // A free worker takes the oldest waiting order and prepares it by waiting.
    private void Worker()
    {
        foreach (Order o in _queue.GetConsumingEnumerable())
        {
            try
            {
                if (Volatile.Read(ref o.State) != Order.Active) continue; // client left while it waited

                Log(o.Client, $"order {o.Id} preparing on {Thread.CurrentThread.Name} ({o.Seconds}s)");
                // Waits the preparation time, or less if the client disconnects (then it returns true).
                bool clientGone = o.Client.Gone.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(o.Seconds));
                if (clientGone) { Log(o.Client, $"order {o.Id} stopped, client gone"); continue; }

                if (Interlocked.CompareExchange(ref o.State, Order.Done, Order.Active) == Order.Active)
                {
                    lock (o.Client.Orders) o.Client.Orders.Remove(o);
                    o.Client.Send($"READY order {o.Id}");
                    Log(o.Client, $"order {o.Id} ready");
                }
            }
            catch (Exception e) { Log("server", $"worker error: {e.Message}"); }
        }
    }

    // The connection ended: cancel its unfinished orders and put their products back.
    private void Disconnect(Conn c)
    {
        c.Gone.Cancel(); // wakes a worker that is preparing one of its orders

        List<Order> unfinished;
        lock (c.Orders) unfinished = c.Orders.ToList();
        foreach (Order o in unfinished)
        {
            // Only if no worker marked it Done at the same moment: the products go back exactly once.
            if (Interlocked.CompareExchange(ref o.State, Order.Cancelled, Order.Active) != Order.Active) continue;
            lock (_stockLock)
                foreach (var (product, quantity) in o.Items) _stock[product] += quantity;
            Log(c, $"order {o.Id} cancelled, products back in stock");
        }

        lock (_providerLock)
            if (_provider == c) { _provider = null; Log(c, "provider left, shop goes on with its stock"); }

        c.Socket.Close();
    }

    // "ORDER coffee 2 tea 1" -> {coffee: 2, tea: 1}
    private static bool ParseItems(string[] parts, out Dictionary<string, int> items, out string error)
    {
        items = new Dictionary<string, int>();
        error = "";
        if (parts.Length < 3 || parts.Length % 2 == 0)
        {
            error = $"usage: {parts[0].ToUpperInvariant()} <product> <quantity> [<product> <quantity> ...]";
            return false;
        }
        for (int i = 1; i < parts.Length; i += 2)
        {
            string product = parts[i].ToLowerInvariant();
            if (!PrepSeconds.ContainsKey(product))
            {
                error = $"unknown product '{Shorten(parts[i])}'. Products: {string.Join(", ", PrepSeconds.Keys)}";
                return false;
            }
            if (!int.TryParse(parts[i + 1], out int quantity) || quantity <= 0 || quantity > MaxQuantity)
            {
                error = $"quantity of {product} must be a number from 1 to {MaxQuantity}, got '{Shorten(parts[i + 1])}'";
                return false;
            }
            items[product] = items.GetValueOrDefault(product) + quantity; // same product twice: add them
        }
        return true;
    }

    private string StockText()
    {
        lock (_stockLock)
            return string.Join(", ", _stock.Select(s => $"{s.Key} ({PrepSeconds[s.Key]}s): {s.Value}"));
    }

    private static string Describe(Dictionary<string, int> items) =>
        string.Join(", ", items.Select(i => $"{i.Value} {i.Key}"));

    // For error messages and the log: at most 30 characters, control bytes shown as '?'.
    private static string Shorten(string s)
    {
        string clean = new(s.Select(ch => char.IsControl(ch) ? '?' : ch).ToArray());
        return clean.Length <= 30 ? clean : clean[..30] + "...";
    }

    private static void Error(Conn c, string message)
    {
        c.Send("ERROR " + message);
        Log(c, "error: " + message);
    }

    // Notices a client whose network is gone after ~20 s instead of the OS default of ~2 hours.
    private static void KeepAlive(Socket s)
    {
        try
        {
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 10);     // s idle
            s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 3);  // s between probes
            s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch (SocketException) { } // shortcut: some systems refuse the tuning; keep-alive then uses OS defaults
    }

    private static void Log(Conn c, string message) =>
        Log(c.Endpoint + (c.IsProvider ? " provider" : ""), message);

    private static void Log(string who, string message) =>
        Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{who}] {message}");
}
