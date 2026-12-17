using Broker;
using Grpc.Net.Client;

var address = args[0];
var channel = GrpcChannel.ForAddress(address);
var client = new Broker.Broker.BrokerClient(channel);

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
    catch
    {
        Console.WriteLine("failed; Broker is off.");
    }
}