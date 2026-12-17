using Broker;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using Google.Protobuf.WellKnownTypes;
using System.Threading.Channels;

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
app.Run();


class BrokerService : Broker.Broker.BrokerBase
{
    static readonly Dictionary<string, long> lastIds = new();
    static readonly object idLock = new();
    internal static readonly BlockingCollection<Message> queue = new();
    internal static readonly List<(string Topic, Channel<Message> Mailbox, string Client)> subscribers = new();

    public override Task<PublishReply> Publish(PublishRequest request, ServerCallContext context)
    {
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
            var message = new Message { Id = id, Topic = request.Topic, Body =  request.Body, Sender = request.Sender, Time = Timestamp.FromDateTime(DateTime.UtcNow) };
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
}        
