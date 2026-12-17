using Broker;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.InteropServices.ObjectiveC;
using Google.Protobuf.WellKnownTypes;
using Google.Protobuf;
using System.Threading.Channels;
using System.Text.Json;

var builder =  WebApplication.CreateBuilder(args);
builder.Services.AddGrpc();
builder.WebHost.ConfigureKestrel((server => 
    server.ListenAnyIP(5060, port => 
        port.Protocols = HttpProtocols.Http2)));
        
var app = builder.Build();
app.MapGrpcService<BrokerService>();
    
_ = Task.Run(() =>
{
    foreach (var m in BrokerService.queue.GetConsumingEnumerable())
    {
        lock (BrokerService.subscribers)
        {
            foreach (var s in BrokerService.subscribers)
            {
                if (s.Topic == m.Topic)
                {
                    s.Mailbox.Writer.TryWrite(m);
                    BrokerService.Log(s.Client, m.Topic + "#" + m.Id + " -> " + m.Body);
                }
            }
        }
    }
});
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
if (File.Exists("tokens.json"))
{
    var text = File.ReadAllText("tokens.json");
    var list = JsonSerializer.Deserialize<List<Entry>>(text, options);
    foreach (var t in list!)
    {
        BrokerService.tokens.Add(t);
        Console.WriteLine(t.Name);
    }
}

// message loading
if (File.Exists("grpc-messages.json"))
{
    var input = File.ReadAllLines("grpc-messages.json");
    foreach (var m in input)
    {
        var msg = JsonParser.Default.Parse<Message>(m);
        BrokerService.messages.Add(msg);
        BrokerService.lastIds[msg.Topic] = msg.Id;
    }
}
app.Run();


class BrokerService : Broker.Broker.BrokerBase
{
    internal static readonly Dictionary<string, long> lastIds = new();
    static readonly object idLock = new();
    internal static readonly BlockingCollection<Message> queue = new();
    internal static readonly List<(string Topic, Channel<Message> Mailbox, string Client)> subscribers = new();
    internal static readonly List<Message> messages = new();
    internal static List<Entry> tokens = new();

    public override Task<PublishReply> Publish(PublishRequest request, ServerCallContext context)
    {
        var header = context.RequestHeaders.GetValue("authorization");
        Entry? found = null;
        foreach (var t in tokens)
        {
            if ("Bearer " + t.Token == header)
            {
                found = t;
            }
        }
        
        if (found == null)
        {
            Log(context.Peer, request.Topic + " -> Unauthenticated");
            throw new RpcException(new Status(StatusCode.Unauthenticated, "unknown or missing token"));
        }

        if (!found.Topics.Contains(request.Topic))
        {
            Log(context.Peer, request.Topic + " -> Forbidden");
            throw new RpcException(new Status(StatusCode.PermissionDenied, "permission denied" ));
        }
        
        if (string.IsNullOrEmpty(request.Topic) ||  string.IsNullOrEmpty(request.Sender) || string.IsNullOrEmpty(request.Body))
        {
            Log(context.Peer, "Publishing error - topic, sender or body was empty/null");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "topic, sender and body are required"));
        }
        long id;
        lock (idLock)
        {
            var last = lastIds.GetValueOrDefault(request.Topic);
            id = ++last;
            lastIds[request.Topic] = id;
            var message = new Message { Id = id, Topic = request.Topic, Body =  request.Body, 
                Sender = request.Sender, Time = Timestamp.FromDateTime(DateTime.UtcNow) };
            messages.Add(message);
            saveToFile(id);
            queue.Add(message);
        }
        
        Log(context.Peer, request.Topic + " #" + id + " -> accepted");
        return Task.FromResult(new PublishReply { Id = id });
    }

    public override async Task Subscribe(SubscribeRequest request, IServerStreamWriter<Message> stream,
        ServerCallContext context)
    {
        var mailbox = Channel.CreateUnbounded<Message>();
        var guest = (request.Topic, mailbox, context.Peer);

        lock (subscribers)
        {
            subscribers.Add(guest);
        }
        Log(context.Peer, " subscribed to " + request.Topic);
        
        try
        {
            await foreach (var m in mailbox.Reader.ReadAllAsync(context.CancellationToken))
            {
                await stream.WriteAsync(m);
            }
        }
        finally 
        {
            lock (subscribers)
            {
                subscribers.Remove(guest);
            }
            Log(context.Peer, "left " + request.Topic);
        }
    }
    
    public override Task<ListTopicsReply> ListTopics(ListTopicsRequest request, ServerCallContext context){
        var reply = new ListTopicsReply();
        lock (idLock)
        {
            Log(context.Peer, "list topics");
            reply.Topics.Add(lastIds);
        }
        return Task.FromResult(reply);
    }
    
    internal static void Log(string client, string text)
    {
        Console.WriteLine(DateTime.Now + " " + client + " " + text);
    }
    void saveToFile(long id)
    {
        List<string> input = new List<string>();
        foreach (var m in messages)
        {
            input.Add(JsonFormatter.Default.Format(m));
            
        }
        File.WriteAllLines("grpc-messages.tmp", input);
        File.Move("grpc-messages.tmp", "grpc-messages.json", true);
        Console.WriteLine(DateTime.Now + " -> Message #" + id + " saved successfully. ");
    }
}        

record Entry(string Token, string Name, List<string> Topics);