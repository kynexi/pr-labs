using System.Net;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Text;

var listener = new HttpListener();
listener.Prefixes.Add("http://localhost:5050/");
listener.Start();
Console.WriteLine("Broker is waiting");

var lastIds = new Dictionary<string, long>();
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

var queue = new BlockingCollection<Message>(); // race condition safe queue
var subscribers = new List<(string Topic, HttpListenerResponse Response)>();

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
                    Console.WriteLine(DateTime.Now + " " + m.Topic + " #" + m.Id + " -> delivered");
                }
                catch (Exception)
                {
                    subscribers.Remove(s);
                    Console.WriteLine(DateTime.Now + " " + m.Topic + " -> subscriber left");
                }
            }
        }
    }

});

while (true)
{
    var context = listener.GetContext();
    var request = context.Request;
    var response = context.Response;
    
    var parts = context.Request.Url!.AbsolutePath.Split('/');
    
    if (parts.Length == 4 && parts[1] == "topics" && parts[3] == "stream" && request.HttpMethod == "GET")
    {
        response.SendChunked = true;
        lock (subscribers)
        {
            subscribers.Add((parts[2], response));
            Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " " + parts[2] + " -> new subscriber");
        }
        continue;
    }
    
    if (request.HttpMethod == "GET" && parts.Length == 2 && parts[1] == "topics")
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(lastIds, options); 
        response.StatusCode = 200;
        response.OutputStream.Write(bytes);
        Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " GET/topics -> 200 OK ");
        response.Close();
        continue;
    }
    if (parts.Length != 4 || !(parts[1] == "topics" && parts[3] == "messages"))
    {
        response.StatusCode = 404;
        Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " -> 404 Wrong Input " + request.Url);
        response.Close();
        continue;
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
                continue;
            }
            response.StatusCode = 202;
            var last = lastIds.GetValueOrDefault(parts[2]);
            var id = ++last;
            var message = new Message(id, parts[2], input.Sender, input.Body, DateTimeOffset.Now);
            lastIds[parts[2]] = id;
            Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " " + parts[2] + " #" + id + " -> 202 Accepted");
            
            queue.Add(message);
            
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, options);
            response.OutputStream.Write(bytes);
        }
        catch (Exception e)
        {
            response.StatusCode = 400;
            Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " -> 400 JSON Error : " + e.Message);
            response.Close();
            continue;
        }
    }
    else
    {
        Console.WriteLine(DateTime.Now + " " + request.RemoteEndPoint + " -> 405 Wrong Request Method " + request.HttpMethod);
        response.StatusCode = 405;
    }
    
    context.Response.Close();
}

record PublishRequest(string Sender, string Body);
record Message(long Id, string Topic, string Sender, string Body, DateTimeOffset Time);