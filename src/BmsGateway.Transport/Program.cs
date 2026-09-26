// using System;
// using System.Net.Http;
// using System.Threading.Tasks;
// using BmsGateway.Transport.Http;

// namespace BmsGateway.Transport;

// static class Program
// {
//     static async Task Main(string[] _)
//     {
//         // 1. Instantiate your transport
//     //     using var transport = new HttpTransport();

//     //     // 2. Start the transport (fires the Stateless Start trigger)
//     //     // await transport.StartAsync();

//     //     // 3. Create a GET request to a public testing endpoint
//     //     using var request = new HttpRequestMessage(HttpMethod.Get, "https://httpXYZbin.org/get");

//     //     Console.WriteLine("Sending GET request to httpbin...");

//     //     // 4. Send the request
//     //     var result = await transport.SendAsync(request);

//     //     // 5. Verify and print the result
//     //     if (result.IsSuccess && result.Value != null)
//     //     {
//     //         var content = await result.Value.Content.ReadAsStringAsync();
//     //         Console.WriteLine("\n--- Success! Response Content ---");
//     //         Console.WriteLine(content);
//     //     }
//     //     else
//     //     {
//     //         Console.WriteLine("\n--- Request Failed ---");
//     //     }

//     //     // 6. Stop the transport
//     //     await transport.StopAsync();
//     // }
// }


// TODO:
// Gzip suffix for '-base64' on device id when compression parameter is set to true
// errordescription column order/headers
// check if multiple devices types can work at once on a single driver instance
// E008 -> warning
// add feature for warnings in addition to errors