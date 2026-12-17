using System.Text.Json;

var client =  new HttpClient();
client.Timeout = Timeout.InfiniteTimeSpan;

var address = args[0];
var topic = args[1];
var user = args[2]; 
var token = args[3];

client.DefaultRequestHeaders.Add("Authorization", "Bearer " + token);
address = address + "/topics/" + topic + "/messages";

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

while (true)
{
    Console.Write("message to send: ");
    var body = Console.ReadLine();
    var message = new publishingMessage(user, body);
    var outMessage = JsonSerializer.SerializeToUtf8Bytes(message, options);

    try
    {
        var response = await client.PostAsync(address, new ByteArrayContent(outMessage));
        if (response.IsSuccessStatusCode)
        {
            Console.WriteLine(DateTime.Now + " -> " + response.StatusCode + " message sent.");
        }
        else
        {
            Console.WriteLine(DateTime.Now + " -> " + response.StatusCode + " message failed.");
        }
    }
    catch
    {
        Console.WriteLine("Broker is shut off.");
    }
    
}

record publishingMessage(string Sender, string Body);