using Microsoft.Extensions.Hosting;
using NAudio.Wave;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using MTCore.Models.Phone.Call;
using System.Net;
using Microsoft.AspNetCore.Http;

namespace MakeCallTest
{
    public class Program
    {
        // --- Configuration ---
        private static string TELEPHONY_SERVER_BASE_URL = "http://localhost:4220"; // Change to your server's URL
        private static string API_ENDPOINT = "/api/v1/calls"; // Change if your endpoint is different
        private static string API_KEY = Environment.GetEnvironmentVariable("MODEMTEL_API_KEY") ?? ""; // Change to your actual API key

        private static string CLIENT_WEBSOCKET_LISTEN_HOST = "localhost"; // Or your machine's IP if server is remote
        private static int CLIENT_WEBSOCKET_LISTEN_PORT = 8088; // Port for our WebSocket server
        private static string CLIENT_WEBSOCKET_PATH = "/voice";
        // --- End Configuration ---

        private static WaveInEvent? waveIn;
        private static BufferedWaveProvider? bufferedWaveProvider;
        private static WaveOutEvent? waveOut;
        private static ClientWebSocket? activeClientSocket; // The socket connected TO our server
        private static WebSocket? serverConnectedSocket; // The socket FROM the telephony server
        private static CancellationTokenSource callCts = new CancellationTokenSource();

        private static readonly HttpClient httpClient = new HttpClient();

        public static async Task Main(string[] args)
        {
            Console.WriteLine("Telephony Test Client Starting...");

            // Start Kestrel to host our WebSocket endpoint
            var hostTask = CreateHostBuilder(args).Build().RunAsync(callCts.Token);

            Console.WriteLine($"WebSocket server listening on ws://{CLIENT_WEBSOCKET_LISTEN_HOST}:{CLIENT_WEBSOCKET_LISTEN_PORT}{CLIENT_WEBSOCKET_PATH}");
            Console.WriteLine("Enter 'call' to initiate a call, 'dtmf <digits>' to send DTMF, 'clear' to send clear command, or 'exit' to quit.");

            // Setup NAudio for playback (mic setup will happen on WebSocket connection)
            SetupPlayback();

            string? line;
            while ((line = Console.ReadLine()?.ToLower()) != "exit")
            {
                if (line == "call")
                {
                    await InitiateCallOnServer();
                }
                else if (line.StartsWith("dtmf "))
                {
                    var digits = line.Substring(5);
                    await SendDtmfOverWebSocket(digits);
                }
                else if (line == "clear")
                {
                    await SendClearCommandOverWebSocket();
                }
                else
                {
                    Console.WriteLine("Unknown command.");
                }
            }

            Console.WriteLine("Exiting...");
            callCts.Cancel(); // Signal shutdown to Kestrel and WebSocket handler
            await hostTask; // Wait for Kestrel to shut down
            CleanupAudio();
            httpClient.Dispose();
        }

        public static IHostBuilder CreateHostBuilder(string[] args) =>
            Host.CreateDefaultBuilder(args)
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder.UseUrls($"http://*:{CLIENT_WEBSOCKET_LISTEN_PORT}"); // Listen on all interfaces for the specified port
                    webBuilder.ConfigureServices(services => { });
                    webBuilder.Configure(app =>
                    {
                        app.UseWebSockets();
                        app.Use(async (context, next) =>
                        {
                            if (context.WebSockets.IsWebSocketRequest)
                            {
                                serverConnectedSocket = await context.WebSockets.AcceptWebSocketAsync();
                                Console.WriteLine("Telephony server connected to our WebSocket.");
                                await Task.Delay(1000); // why is this needed? without it the websocket is aborted... we seem to be connecting too fast? whats going on here
                                await HandleWebSocketCommunication(serverConnectedSocket, callCts.Token);
                            }
                            else
                            {
                                context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
                                await context.Response.WriteAsync("Expected WebSocket request.");
                            }

                            await next(context);
                        });
                    });
                })
                .ConfigureLogging(logging =>
                {
                    logging.ClearProviders(); // Optional: Remove default providers
                    logging.AddConsole();
                    logging.SetMinimumLevel(LogLevel.Warning); // Adjust log level as needed
                });


        private static async Task InitiateCallOnServer()
        {
            if (serverConnectedSocket != null && serverConnectedSocket.State == WebSocketState.Open)
            {
                Console.WriteLine("A call is already in progress or socket is busy. Please wait or restart.");
                return;
            }

            Console.Write("Enter Phone Number ID: ");
            string phoneNumberId = Console.ReadLine() ?? string.Empty;
            Console.Write("Enter Destination Number (To): ");
            string to = Console.ReadLine() ?? string.Empty;

            // Construct the StreamUrl. IMPORTANT: This URL must be reachable by your Telephony Server.
            // If testing locally and server is also local, localhost might work.
            // If server is remote, CLIENT_WEBSOCKET_LISTEN_HOST must be your public IP or a tunneled address (e.g., ngrok).
            string streamUrl = $"ws://{CLIENT_WEBSOCKET_LISTEN_HOST}:{CLIENT_WEBSOCKET_LISTEN_PORT}{CLIENT_WEBSOCKET_PATH}";

            var callModel = new CallInitiateModel
            {
                PhoneNumberId = phoneNumberId,
                To = to,
                StreamUrl = streamUrl
                // StatusCallback = "http://your-status-callback.com/status" // Optional
            };

            try
            {
                Console.WriteLine($"Initiating call with StreamUrl: {streamUrl}");
                var request = new HttpRequestMessage(HttpMethod.Post, $"{TELEPHONY_SERVER_BASE_URL}{API_ENDPOINT}");
                request.Headers.Add("X-API-Key", API_KEY);
                request.Content = JsonContent.Create(callModel);

                HttpResponseMessage response = await httpClient.SendAsync(request);

                if (response.IsSuccessStatusCode)
                {
                    var successResponse = await response.Content.ReadFromJsonAsync<SuccessResponse>();
                    Console.WriteLine($"Call initiated successfully. Server Call ID: {successResponse?.Data?.CallId ?? "N/A"}. Waiting for WebSocket connection from server...");
                    // Now we wait for the server to connect to our WebSocket endpoint defined in CreateHostBuilder
                }
                else
                {
                    var errorBody = await response.Content.ReadAsStringAsync();
                    Console.WriteLine($"Error initiating call: {response.StatusCode}");
                    try
                    {
                        var errorResponse = JsonSerializer.Deserialize<ErrorResponse>(errorBody);
                        if (errorResponse?.Error != null)
                        {
                            Console.WriteLine($"Error Message: {errorResponse.Error.Message}, Code: {errorResponse.Error.Code}");
                        }
                        else
                        {
                            Console.WriteLine($"Raw error response: {errorBody}");
                        }
                    }
                    catch { Console.WriteLine($"Raw error response: {errorBody}"); }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception during call initiation: {ex.Message}");
            }
        }

        private static void SetupPlayback()
        {
            // For playing audio received from the WebSocket
            // Assuming 16-bit PCM, 8000 Hz, 1 channel
            var waveFormat = new WaveFormat(8000, 16, 1);
            bufferedWaveProvider = new BufferedWaveProvider(waveFormat)
            {
                BufferDuration = TimeSpan.FromMinutes(5), // Store up to 5 mins of audio
                DiscardOnBufferOverflow = true,
                ReadFully = false,
                BufferLength = 8096
            };

            waveOut = new WaveOutEvent();
            waveOut.Init(bufferedWaveProvider);
            waveOut.Play();
            Console.WriteLine("Audio playback initialized.");
        }

        private static void SetupMicrophone(WebSocket socket, CancellationToken token)
        {
            if (WaveInEvent.DeviceCount == 0)
            {
                Console.WriteLine("No microphone detected. Will not send audio.");
                return;
            }

            waveIn = new WaveInEvent
            {
                // Assuming 16-bit PCM, 8000 Hz, 1 channel for microphone input
                WaveFormat = new WaveFormat(8000, 16, 1),
                BufferMilliseconds = 50 // Smaller buffer for lower latency
            };

            waveIn.DataAvailable += async (s, e) =>
            {
                if (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
                {
                    try
                    {
                        // e.Buffer contains the audio data, e.BytesRecorded has the length
                        await socket.SendAsync(new ArraySegment<byte>(e.Buffer, 0, e.BytesRecorded), WebSocketMessageType.Binary, true, token);
                    }
                    catch (OperationCanceledException) { /* Expected on close */ }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Error sending mic audio: {ex.Message}");
                    }
                }
            };

            waveIn.RecordingStopped += (s, e) =>
            {
                Console.WriteLine("Microphone recording stopped.");
                waveIn?.Dispose();
                waveIn = null;
            };

            try
            {
                waveIn.StartRecording();
                Console.WriteLine("Microphone recording started.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to start microphone: {ex.Message}");
                waveIn?.Dispose();
                waveIn = null;
            }
        }


        private static async Task HandleWebSocketCommunication(WebSocket webSocket, CancellationToken token)
        {
            // Reset call cancellation token for this new call
            callCts = CancellationTokenSource.CreateLinkedTokenSource(token); // Link to overall program token
            var currentCallToken = callCts.Token;


            // Setup microphone for this connection
            SetupMicrophone(webSocket, currentCallToken);

            var buffer = new byte[8192]; // 8KB buffer

            try
            {
                while (webSocket.State == WebSocketState.Open && !currentCallToken.IsCancellationRequested)
                {
                    var result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), currentCallToken);

                    if (currentCallToken.IsCancellationRequested) break;

                    if (result.MessageType == WebSocketMessageType.Binary)
                    {
                        if (bufferedWaveProvider != null && result.Count > 0)
                        {
                            bufferedWaveProvider.AddSamples(buffer, 0, result.Count);
                        }
                    }
                    else if (result.MessageType == WebSocketMessageType.Text)
                    {
                        var message = Encoding.UTF8.GetString(buffer, 0, result.Count);
                        Console.WriteLine($"Received Text from Server: {message}");
                        if (message.StartsWith("DTMF:"))
                        {
                            // Handle DTMF received from server if needed (e.g., display)
                            Console.WriteLine($"Server sent DTMF: {message.Substring(5)}");
                        }
                    }
                    else if (result.MessageType == WebSocketMessageType.Close)
                    {
                        Console.WriteLine("WebSocket close received from server.");
                        await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client acknowledging close", CancellationToken.None); // Use CancellationToken.None for close handshake
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("WebSocket communication cancelled.");
            }
            catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely)
            {
                Console.WriteLine("WebSocket connection closed prematurely by server.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error during WebSocket communication: {ex.Message}");
            }
            finally
            {
                Console.WriteLine("WebSocket communication ended.");
                if (webSocket.State == WebSocketState.Open || webSocket.State == WebSocketState.CloseReceived)
                {
                    try { await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None); }
                    catch { /* Ignored */ }
                }
                webSocket.Dispose();
                serverConnectedSocket = null;

                // Stop microphone for this call
                waveIn?.StopRecording(); // This will trigger RecordingStopped event which disposes waveIn

                // Clear playback buffer for next call
                bufferedWaveProvider?.ClearBuffer();

                // Cancel any operations tied to this specific call
                if (!callCts.IsCancellationRequested)
                {
                    callCts.Cancel(); // Cancel this specific call's operations
                }
                callCts.Dispose();
                callCts = new CancellationTokenSource(); // Prepare for a new call or program exit

                Console.WriteLine("Ready for new command or 'exit'.");
            }
        }

        private static async Task SendDtmfOverWebSocket(string digits)
        {
            if (serverConnectedSocket != null && serverConnectedSocket.State == WebSocketState.Open)
            {
                Console.WriteLine($"Sending DTMF: {digits}");
                string dtmfMessage = $"DTMF:{digits}";
                var messageBytes = Encoding.UTF8.GetBytes(dtmfMessage);
                await serverConnectedSocket.SendAsync(new ArraySegment<byte>(messageBytes), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            else
            {
                Console.WriteLine("WebSocket not connected. Cannot send DTMF.");
            }
        }

        private static async Task SendClearCommandOverWebSocket()
        {
            if (serverConnectedSocket != null && serverConnectedSocket.State == WebSocketState.Open)
            {
                Console.WriteLine("Sending 'clear' command.");
                var messageBytes = Encoding.UTF8.GetBytes("clear");
                await serverConnectedSocket.SendAsync(new ArraySegment<byte>(messageBytes), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            else
            {
                Console.WriteLine("WebSocket not connected. Cannot send 'clear' command.");
            }
        }

        private static void CleanupAudio()
        {
            waveIn?.StopRecording(); // will dispose in event handler
            waveIn?.Dispose(); // dispose if not already
            waveIn = null;

            waveOut?.Stop();
            waveOut?.Dispose();
            waveOut = null;

            bufferedWaveProvider = null; // NAudio disposes this internally with WaveOut usually
            Console.WriteLine("Audio resources cleaned up.");
        }
    }

    // You might want a class for the API response as well
    public class ApiError
    {
        public string Message { get; set; }
        public string Code { get; set; }
    }

    public class ErrorResponse
    {
        public ApiError Error { get; set; }
    }

    public class SuccessData
    {
        // Define based on what your server actually returns in result.Data
        // For example, if it returns a CallId:
        public string CallId { get; set; }
        // Add other properties as needed
    }

    public class SuccessResponse
    {
        public SuccessData Data { get; set; }
    }
}
