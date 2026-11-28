using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lab3;

// One datagram = one message, written as a JSON object. For example:
//   {"type":"msg","id":"3f2a...","name":"Ana","text":"hello everyone"}
// A datagram arrives whole or not at all, so no delimiter and no length prefix are needed.
public sealed record Message
{
    // Types
    public const string Join = "join";       // multicast: "I want to join with this name"
    public const string Taken = "taken";     // unicast:   "that name is mine, you can't join"
    public const string Hello = "hello";     // unicast:   answer to join, "I am online"
    public const string Alive = "alive";     // multicast: "I joined" / "I am still here"
    public const string Leave = "leave";     // multicast: "goodbye"
    public const string General = "msg";     // multicast: a message of the general channel
    public const string Private = "private"; // unicast:   an encrypted private message

    public const int MaxText = 500;       // characters
    public const int MaxName = 32;        // characters
    public const int MaxDatagram = 8192;  // bytes; enough for 500 characters in the worst case

    public string Type { get; init; } = "";
    public string Id { get; init; } = "";    // random, new at every start: who sent it
    public string Name { get; init; } = "";
    public string? Text { get; init; }       // only in "msg"
    public byte[]? Nonce { get; init; }      // only in "private" (base64 in the JSON)
    public byte[]? Data { get; init; }       // only in "private": encrypted text + tag

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // ă stays 2 bytes, not ă
    };

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    // Returns the message, or null and the reason why the datagram must be dropped.
    // Everything here comes from the network, so nothing is trusted.
    public static Message? Parse(ReadOnlySpan<byte> bytes, out string error)
    {
        error = "";
        if (bytes.Length > MaxDatagram) { error = "too long"; return null; }

        Message? m;
        try { m = JsonSerializer.Deserialize<Message>(bytes, Json); }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            error = "not a chat message";
            return null;
        }

        if (m == null || m.Type == null || m.Id == null || m.Name == null) error = "missing field";
        else if (m.Id.Length is < 1 or > 64 || !IsValidName(m.Name)) error = "bad id or name";
        else if (m.Type is not (Join or Taken or Hello or Alive or Leave or General or Private)) error = "unknown type";
        else if (m.Type == General && !IsValidText(m.Text)) error = "bad text";
        else if (m.Type == Private && (m.Nonce == null || m.Data == null)) error = "missing field";

        return error == "" ? m : null;
    }

    // No spaces (for /msg name text) and no strange characters (the name is part of the log file name).
    public static bool IsValidName(string name) =>
        name.Length is >= 1 and <= MaxName && name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');

    // Control characters are refused: they could move the cursor or change the colours of the console.
    public static bool IsValidText(string? text) =>
        !string.IsNullOrEmpty(text) && text.EnumerateRunes().Count() <= MaxText && !text.Any(char.IsControl);
}
