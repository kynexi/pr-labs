using System.Net;
using System.Net.Sockets;

namespace Lab2;

// The client and the provider: one program, the provider just says PROVIDER first.
// Two threads: one reads the keyboard and sends, the other receives and prints,
// so messages from the server show up even while the user is typing.
public static class Client
{
    private static volatile bool _quitting;

    public static int Run(string host, int port, bool provider)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            IPAddress ip = Dns.GetHostAddresses(host).First(a => a.AddressFamily == AddressFamily.InterNetwork);
            socket.Connect(new IPEndPoint(ip, port));
        }
        catch (Exception e) when (e is SocketException or InvalidOperationException)
        {
            Console.WriteLine($"cannot connect to {host}:{port}: {e.Message}");
            return 1;
        }

        Console.WriteLine($"connected to {socket.RemoteEndPoint} as {(provider ? "provider" : "client")}");
        Console.WriteLine(provider
            ? "commands: MENU | DELIVER coffee 20 croissant 10 | QUIT"
            : "commands: MENU | ORDER coffee 1 tea 2 croissant 1 | QUIT");

        new Thread(() => Receive(socket)) { IsBackground = true }.Start();

        try
        {
            if (provider) Protocol.SendLine(socket, "PROVIDER");
            string? input;
            while ((input = Console.ReadLine()) != null)
            {
                input = input.Trim();
                if (input == "") continue;
                if (input.Equals("quit", StringComparison.OrdinalIgnoreCase)) break;
                Protocol.SendLine(socket, input);
            }
        }
        catch (SocketException) { Console.WriteLine("connection lost"); return 1; }

        _quitting = true;
        socket.Shutdown(SocketShutdown.Both);
        socket.Close();
        return 0;
    }

    private static void Receive(Socket socket)
    {
        var reader = new LineReader(socket, 64 * 1024);
        try
        {
            string? line;
            while ((line = reader.ReadLine(out _)) != null)
                Console.WriteLine("< " + line);
            if (!_quitting) Console.WriteLine("server closed the connection");
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            if (!_quitting) Console.WriteLine("connection to the server lost");
        }
        Environment.Exit(0);
    }
}
