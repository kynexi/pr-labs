using System.Net;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Text;
using System.IO;

var listener = new HttpListener();
listener.Prefixes.Add("http://+:5050/");
listener.Start();
Console.WriteLine("Broker is waiting");

var lastIds = new Dictionary<string, long>();
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

var queue = new BlockingCollection<Message>(); // race condition safe queue
var subscribers = new List<(string Topic, HttpListenerResponse Response, string Client)>();
var messages = new List<Message>();

// loading from messages.json
if (File.Exists("messages.json"))
{
    var inputText =  File.ReadAllText("messages.json");
    var input = JsonSerializer.Deserialize<List<Message>>(inputText, options);
    foreach (var m in input)
    {
        messages.Add(m);
        lastIds[m.Topic] = m.Id;
    }
}

// no strangers
var tok = new List<Entry>();
if (File.Exists("tokens.json"))
{
    var inputText =  File.ReadAllText("tokens.json");
    tok = JsonSerializer.Deserialize<List<Entry>>(inputText, options);
}


_ = Task.Run(() =>
{
    foreach (var m in queue.GetConsumingEnumerable())
    {
        var line = JsonSerializer.Serialize(m, options) + "\n";
        var data = Encoding.UTF8.GetBytes(line);

        lock (subscribers)
        {
            foreach (var s in subscribers.ToList())
            {
                if (s.Topic != m.Topic)
                {
                    continue;
                }
                try
                {
                    s.Response.OutputStream.Write(data);
                    s.Response.OutputStream.Flush();
                    Console.WriteLine(DateTime.Now + " " + s.Client + " " + m.Topic + " #" + m.Id + " -> delivered to : " + s.Client);
                }
                catch (Exception)
                {
                    subscribers.Remove(s);
                    Console.WriteLine(DateTime.Now + " " + s.Client + " "  + m.Topic + " -> subscriber left");
                }
            }
        }
    }

});

var idLock = new object();

while (true)
{
    var context = listener.GetContext();
    _ = Task.Run(() =>
    {
        try
        {
            Handle(context);
        }
        catch (Exception e)
        {
            Console.WriteLine(DateTime.Now + " -> Bad Request : " + e.Message);
            context.Response.Abort();
        }
    });
}

void Handle(HttpListenerContext context)
{
    var request = context.Request;
    var response = context.Response;
    
    var parts = context.Request.Url!.AbsolutePath.Split('/');
    
    if (parts.Length == 4 && parts[1] == "topics" && parts[3] == "stream" && request.HttpMethod == "GET")
    {
        response.SendChunked = true;
        lock (subscribers)
        {
            subscribers.Add((parts[2], response, request.RemoteEndPoint.ToString()));
            Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " " + parts[2] + " -> new subscriber");
        }
        return;
    }
    
    if (request.HttpMethod == "GET" && parts.Length == 2 && parts[1] == "topics")
    {
        byte[] bytes;
        lock (idLock)
        {
            bytes = JsonSerializer.SerializeToUtf8Bytes(lastIds, options); 
        }
        response.StatusCode = 200;
        response.OutputStream.Write(bytes);
        Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " GET/topics -> 200 OK ");
        response.Close();
        return;
    }
    if (parts.Length != 4 || !(parts[1] == "topics" && parts[3] == "messages"))
    {
        response.StatusCode = 404;
        Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " -> 404 Wrong Input " + request.Url);
        response.Close();
        return;
    }
    if (request.HttpMethod == "POST")
    {
        var reader = new StreamReader(request.InputStream);
        var body = reader.ReadToEnd();
        try
        {
            var input = JsonSerializer.Deserialize<PublishRequest>(body, options);
            if (input.Sender == null || input.Body == null)
            {
                response.StatusCode = 400;
                Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " -> 400 JSON is empty. ");
                response.Close();
                return;
            }
            
            var header = request.Headers["authorization"];
            Entry? found = null;
            foreach (var t in tok)
            {
                if ("Bearer " + t.Token == header)
                {
                    found = t;
                }
            }
            
            if (found  == null)
            {
                response.StatusCode = 401;
                response.AddHeader("WWW-Authenticate", "Bearer");
                Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint +  " -> 401 Unauthorized ");
                response.Close();
                return;
            }

            if (!found.Topics.Contains(parts[2]))
            {
                response.StatusCode = 403;
                Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " " + parts[2] + " -> 403 Forbidden");
                response.Close();
                return;
            }

            response.StatusCode = 202;
            Message message;
            lock (idLock)
            {
                var last = lastIds.GetValueOrDefault(parts[2]);
                var id = ++last;
                message = new Message(id, parts[2], input.Sender, input.Body, DateTimeOffset.Now);
                lastIds[parts[2]] = id;
                messages.Add(message);
                saveToFile(id);
                Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " " + parts[2] + " #" + id + " -> 202 Accepted");
            
                queue.Add(message);
            }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, options);
            response.OutputStream.Write(bytes);
        }
        catch (Exception e)
        {
            response.StatusCode = 400;
            Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " -> 400 JSON Error : " + e.Message);
            response.Close();
            return;
        }
    }
    else
    {
        Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " -> 405 Wrong Request Method " + request.HttpMethod);
        response.StatusCode = 405;
    }
    
    context.Response.Close();
}

void saveToFile(long id)
{
    var bytes = JsonSerializer.Serialize(messages, options);
    File.WriteAllText("messages.tmp", bytes);
    File.Move("messages.tmp", "messages.json", true);
    Console.WriteLine(DateTime.Now + " -> Message #" + id + " saved successfully. ");
}
record PublishRequest(string Sender, string Body);
record Message(long Id, string Topic, string Sender, string Body, DateTimeOffset Time);
record Entry(string Token, string Name, List<string> Topics);