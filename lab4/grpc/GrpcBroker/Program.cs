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
        Console.WriteLine("Delivering message " + m.Id + " to " + m.Topic);
        lock (BrokerService.subscribers)
        {
            foreach (var s in BrokerService.subscribers)
            {
                if (s.Topic == m.Topic)
                {
                    s.Mailbox.Writer.TryWrite(m);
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
    internal static readonly List<(string Topic, Channel<Message> Mailbox)> subscribers = new();
    
    public override Task<PublishReply> Publish(PublishRequest request, ServerCallContext context)
    {
        long id;
        lock (idLock)
        {
            var last = lastIds.GetValueOrDefault(request.Topic);
            id = ++last;
            lastIds[request.Topic] = id;
            var message = new Message { Id = id, Topic = request.Topic, Body =  request.Body, Sender = request.Sender, Time = Timestamp.FromDateTime(DateTime.UtcNow) };
            queue.Add(message);
        }
        
        Console.WriteLine("Publish : " + request.Sender + " says " + request.Body + " to " + request.Topic);
        return Task.FromResult(new PublishReply { Id = id });
    }

    public override async Task Subscribe(SubscribeRequest request, IServerStreamWriter<Message> stream,
        ServerCallContext context)
    {
        var mailbox = Channel.CreateUnbounded<Message>();
        var guest = (request.Topic, mailbox);

        lock (subscribers)
        {
            subscribers.Add(guest);
        }
        Console.WriteLine(context.Peer + " subscribed to " + request.Topic);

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
            Console.WriteLine(context.Peer + " left " + request.Topic);
        }
    }
}        