using Broker;
using Grpc.Net.Client;
using Grpc.Core;

if (args.Length < 4)
{
    Console.WriteLine("usage: GrpcPublisher <broker address> <topic> <name> <token>");
    return;
}

var address = args[0];
var token = args[3];
var channel = GrpcChannel.ForAddress(address);
var client = new Broker.Broker.BrokerClient(channel);
var headers = new Metadata{ { "Authorization", "Bearer " + token } };

// for GET /topics
try
{
    var list = await client.ListTopicsAsync(new ListTopicsRequest());
    Console.WriteLine(list.Topics);
}
catch (RpcException e)
{
    Console.WriteLine(e.StatusCode + " -- couldn't get topics;");
}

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
        }, headers);
        Console.WriteLine("sent, id " + reply.Id);
    }
    catch (RpcException e)
    {
        Console.WriteLine(e.StatusCode + " -- failed;");
    }
}