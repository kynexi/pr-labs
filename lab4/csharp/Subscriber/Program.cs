using System.Text.Json;

var client =  new HttpClient();
client.Timeout = Timeout.InfiniteTimeSpan;

var address = args[0];
var topic = args[1];
address = address + "/topics/" + topic + "/stream";

var request = await client.GetStreamAsync(address);
var reader = new StreamReader(request);
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

while (true)
{
    var response = reader.ReadLine();
    if (response == null) break;
    var input = JsonSerializer.Deserialize<Message>(response, options);
    Console.WriteLine(DateTime.Now + topic + " -> new message received.");
    Console.WriteLine("[" + topic + "] " + input.Sender + ": " + input.Body + "\n");
}

record Message(string Sender, string Body);