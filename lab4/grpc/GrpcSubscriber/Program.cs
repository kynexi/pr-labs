using Broker;
using Grpc.Core;
using Grpc.Net.Client;

if (args.Length < 2)
{
    Console.WriteLine("usage: GrpcSubscriber <broker address> <topic>");
    return;
}

var address = args[0];
var topic = args[1];

var channel = GrpcChannel.ForAddress(address);
var client = new Broker.Broker.BrokerClient(channel);

var call = client.Subscribe(new SubscribeRequest { Topic = topic });

try
{
    await foreach (var m in call.ResponseStream.ReadAllAsync())
    {
        Console.WriteLine("[" + m.Topic + "] " + m.Sender + ": " + m.Body);
    }
}
catch
{
    Console.WriteLine("Broker is off. Try again later.");
}