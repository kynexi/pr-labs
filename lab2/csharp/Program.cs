using Lab2;

// lab2 server   [--port 5050] [--workers N]
// lab2 client   [--host 127.0.0.1] [--port 5050]
// lab2 provider [--host 127.0.0.1] [--port 5050]

string Arg(string name, string fallback)
{
    int i = Array.IndexOf(args, "--" + name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}

string role = args.Length > 0 ? args[0] : "";
int port = int.Parse(Arg("port", "5050"));

switch (role)
{
    case "server":
        // --workers only for the demo (more clients than workers); default = one per logical processor.
        int workers = int.Parse(Arg("workers", Environment.ProcessorCount.ToString()));
        try { new Server(port, workers).Run(); }
        catch (System.Net.Sockets.SocketException e) when (e.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse)
        {
            Console.WriteLine($"port {port} is already in use, start with another one: --port 5051");
            return 1;
        }
        return 0;

    case "client":
    case "provider":
        return Client.Run(Arg("host", "127.0.0.1"), port, role == "provider");

    default:
        Console.WriteLine("usage:");
        Console.WriteLine("  lab2 server   [--port 5050] [--workers N]");
        Console.WriteLine("  lab2 client   [--host 127.0.0.1] [--port 5050]");
        Console.WriteLine("  lab2 provider [--host 127.0.0.1] [--port 5050]");
        return 1;
}
