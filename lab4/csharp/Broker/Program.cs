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
                    Console.WriteLine("Delivered message " + m.Id + " to " + m.Topic);
                }
                catch (Exception)
                {
                    subscribers.Remove(s);
                    Console.WriteLine("A subscriber left " + s.Topic);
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
    
    
    Console.WriteLine("Someone tried a " + context.Request.HttpMethod + " Method");
    Console.WriteLine("someone did a " + context.Request.Url);
    var parts = context.Request.Url!.AbsolutePath.Split('/');
    
    if (parts.Length == 4 && parts[1] == "topics" && parts[3] == "stream" && request.HttpMethod == "GET")
    {
        response.SendChunked = true;
        lock (subscribers)
        {
            subscribers.Add((parts[2], response));
            Console.WriteLine("New subscriber for " + parts[2]);
        }
        continue;
    }
    
    if (request.HttpMethod == "GET" && parts.Length == 2 && parts[1] == "topics")
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(lastIds, options); 
        response.OutputStream.Write(bytes);
        response.StatusCode = 200;
        response.Close();
        continue;
    }
    if (parts.Length != 4 || !(parts[1] == "topics" && parts[3] == "messages"))
    {
        response.StatusCode = 404;
        response.Close();
        continue;
    }
    Console.WriteLine("Topic: " + parts[2]);
    if (request.HttpMethod == "POST")
    {
        var reader = new StreamReader(request.InputStream);
        var body = reader.ReadToEnd();
        try
        {
            var input = JsonSerializer.Deserialize<PublishRequest>(body, options);
            response.StatusCode = 202;
            var last = lastIds.GetValueOrDefault(parts[2]);
            var id = ++last;
            var message = new Message(id, parts[2], input.Sender, input.Body, DateTimeOffset.Now);
            lastIds[parts[2]] = id;
            Console.WriteLine("#" + lastIds[parts[2]] + " " + input.Sender + " says " + input.Body);
            Console.WriteLine(message);
            
            queue.Add(message);
            
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, options);
            response.OutputStream.Write(bytes);
        }
        catch (Exception e)
        {
            response.StatusCode = 400;
            Console.WriteLine(e.Message + "\n Error on json");
            response.Close();
            continue;
        }
    }
    else
    {
        response.StatusCode = 405;
    }
    
    context.Response.Close();
}

record PublishRequest(string Sender, string Body);
record Message(long Id, string Topic, string Sender, string Body, DateTimeOffset Time);