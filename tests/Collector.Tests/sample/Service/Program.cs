using Microsoft.Data.Sqlite;
using Newtonsoft.Json;

using var connection = new SqliteConnection("Data Source=:memory:");
Console.WriteLine(JsonConvert.SerializeObject(new { Copied.Greeting.Text, Shared = Shared.Name.Text, connection.State }));
