using System.Text.Json;

var client =  new HttpClient();
client.Timeout = Timeout.InfiniteTimeSpan;

var address = args[0];
var topic = args[1];
var user = args[2]; 
address = address + "/topics/" + topic + "/messages";

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

while (true)
{
    Console.Write("message to send: ");
    var body = Console.ReadLine();
    var message = new publishingMessage(user, body);
    var outMessage = JsonSerializer.SerializeToUtf8Bytes(message, options);
    
    await client.PostAsync(address, new ByteArrayContent(outMessage));
}

record publishingMessage(string Sender, string Body);