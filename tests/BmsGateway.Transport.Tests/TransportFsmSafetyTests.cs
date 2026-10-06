// TODO: Implement this
// using System.Net.Http;
// using System.Threading.Tasks;
// using BmsGateway.Transport.Http;
// using Xunit;
// using FsCheck;

// public class TransportFsmSafetyTests
// {
//     public enum TransportAction
//     {
//         Start,
//         Stop,
//         Send,
//         Fault
//     }

//     [Theory]
//     [InlineData(new[] { TransportAction.Start, TransportAction.Send, TransportAction.Stop })]
//     [InlineData(new[] { TransportAction.Start, TransportAction.Fault, TransportAction.Stop })]
//     [InlineData(new[] { TransportAction.Start, TransportAction.Send, TransportAction.Send, TransportAction.Stop })]
//     public async Task State_Machine_Sequence_Does_Not_Throw_Unexpected_Exceptions(TransportAction[] actions)
//     {
//         using var transport = new HttpTransport();

//         foreach (var action in actions)
//         {
//             try
//             {
//                 switch (action)
//                 {
//                     case TransportAction.Start:
//                         await transport.StartAsync();
//                         break;
//                     case TransportAction.Stop:
//                         await transport.StopAsync();
//                         break;
//                     case TransportAction.Send:
//                         using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, "https://httpbin.org/get");
//                         await transport.SendAsync(req);
//                         break;
//                 }
//             }
//             catch (InvalidOperationException)
//             {
//                 // Expected FSM rejection exceptions are safe; we just ensure 
//                 // no unhandled state corruption or crashes occur.
//             }
//         }
//     }
// }