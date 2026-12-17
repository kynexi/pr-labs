using Broker;
using Grpc.Net.Client;
using Grpc.Core;

if (args.Length < 3)
{
    Console.WriteLine("usage: GrpcPublisher <broker address> <topic> <name>");
    return;
}

var address = args[0];
var channel = GrpcChannel.ForAddress(address);
var client = new Broker.Broker.BrokerClient(channel);


//var list = await client.ListTopicsAsync(new ListTopicsRequest());
//.WriteLine(list.Topics);

while (true)
{
    Console.Write("Message to send: ");
    var body = Console.ReadLine() ?? "";

    try
    {
        var reply = await client.PublishAsync(new PublishRequest
        {
            Sender = args[2],
            Body = body,
            Topic = args[1]
        });
        Console.WriteLine("sent, id " + reply.Id);
    }
    catch (RpcException e)
    {
        Console.WriteLine(e.StatusCode + " -- failed;");
    }
}