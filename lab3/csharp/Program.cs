using System.Net;
using System.Net.Sockets;
using System.Text;
using Lab3;

// lab3 --name Ana --port 5060 --pass "our passphrase" [--iface 192.168.1.10]

string? Arg(string name)
{
    int i = Array.IndexOf(args, "--" + name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

// So that ă, ș, ț can be typed and shown in a Windows console.
Console.OutputEncoding = Encoding.UTF8;
if (OperatingSystem.IsWindows() && !Console.IsInputRedirected)
    Console.InputEncoding = Encoding.Unicode;

string? name = Arg("name"), pass = Arg("pass"), ifaceText = Arg("iface");
IPAddress iface = IPAddress.Any; // Any = the operating system chooses the network interface

if (name == null || !Message.IsValidName(name)
    || !int.TryParse(Arg("port"), out int port) || port < 1 || port > 65535
    || string.IsNullOrEmpty(pass)
    || (ifaceText != null && !IPAddress.TryParse(ifaceText, out iface!)))
{
    Console.WriteLine("usage: lab3 --name NAME --port PORT --pass PASSPHRASE [--iface LOCAL_IP]");
    Console.WriteLine($"  NAME: 1 to {Message.MaxName} letters, digits, '-' or '_'");
    return 1;
}

try
{
    return new Chat(name, port, pass, iface).Run();
}
catch (SocketException e) // only while starting: wrong --iface, port not allowed, no network
{
    Console.WriteLine($"cannot start the chat: {e.Message}");
    return 1;
}
