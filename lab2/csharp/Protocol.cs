using System.Net.Sockets;
using System.Text;

namespace Lab2;

// Every message is one line of UTF-8 text ending with '\n'.
// TCP is a stream of bytes, not of messages: one Receive can hold half a message,
// or several messages. So we collect bytes and cut them at every '\n'.
public sealed class LineReader
{
    private readonly Socket _socket;
    private readonly int _maxLine;
    private readonly byte[] _buffer = new byte[1024];
    private int _pos, _len;                        // unread bytes are _buffer[_pos.._len)
    private readonly List<byte> _line = new();     // the message being collected
    private bool _discarding;                      // skipping the rest of a too-long message

    public LineReader(Socket socket, int maxLine)
    {
        _socket = socket;
        _maxLine = maxLine;
    }

    // Returns the next message, or null when the other side closed the connection.
    // tooLong = true means a message passed maxLine bytes; the rest of it, up to its '\n', is skipped.
    // Throws SocketException when the connection breaks (for example, reset).
    public string? ReadLine(out bool tooLong)
    {
        tooLong = false;
        while (true)
        {
            while (_pos < _len)
            {
                byte b = _buffer[_pos++];
                if (b == '\n')
                {
                    if (_discarding) { _discarding = false; continue; }
                    string line = Encoding.UTF8.GetString(_line.ToArray()).TrimEnd('\r');
                    _line.Clear();
                    return line;
                }
                if (_discarding) continue;
                if (_line.Count < _maxLine) { _line.Add(b); continue; }

                _line.Clear();
                _discarding = true;
                tooLong = true;
                return "";
            }

            _len = _socket.Receive(_buffer);
            _pos = 0;
            if (_len == 0) return null; // 0 bytes = the other side closed the connection
        }
    }
}

public static class Protocol
{
    // Send can send only part of the bytes, so we loop until all are sent.
    public static void SendLine(Socket socket, string line)
    {
        byte[] data = Encoding.UTF8.GetBytes(line + "\n");
        int sent = 0;
        while (sent < data.Length)
            sent += socket.Send(data, sent, data.Length - sent, SocketFlags.None);
    }
}
