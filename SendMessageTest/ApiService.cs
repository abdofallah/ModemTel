using MTCore.Models.Phone.Message;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace SendMessageTest
{
    public class ApiService
    {
        private readonly HttpClient _httpClient;
        private readonly string _baseUrl;

        public ApiService(string baseUrl)
        {
            _baseUrl = baseUrl.TrimEnd('/');
            _httpClient = new HttpClient();
        }

        public async Task SendMessageAsync(string apiKey, MessageSendModel message)
        {
            var requestUrl = $"{_baseUrl}/api/v1/messages";

            _httpClient.DefaultRequestHeaders.Clear();
            _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            // Assuming API key is passed in a header named "X-Api-Key"
            _httpClient.DefaultRequestHeaders.Add("X-Api-Key", apiKey);

            try
            {
                Console.WriteLine($"Sending POST request to: {requestUrl}");
                Console.WriteLine($"With body: {JsonSerializer.Serialize(message, new JsonSerializerOptions { WriteIndented = true })}");

                HttpResponseMessage response = await _httpClient.PostAsJsonAsync(requestUrl, message);

                string responseBody = await response.Content.ReadAsStringAsync();

                Console.WriteLine($"\nResponse Status: {(int)response.StatusCode} {response.ReasonPhrase}");
                //Console.WriteLine($"Response Body: {responseBody}"); // Raw body for debugging

                if (response.IsSuccessStatusCode)
                {
                    var apiResponse = JsonSerializer.Deserialize<ApiResponse<MessageResponseModel>>(responseBody,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    if (apiResponse?.Data != null)
                    {
                        Console.ForegroundColor = ConsoleColor.Green;
                        Console.WriteLine("Message sent successfully!");
                        Console.WriteLine("--- Response Data ---");
                        Console.WriteLine($"  ID: {apiResponse.Data.Id}");
                        Console.WriteLine($"  PhoneNumberId: {apiResponse.Data.PhoneNumberId}");
                        Console.WriteLine($"  From: {apiResponse.Data.From}");
                        Console.WriteLine($"  To: {apiResponse.Data.To}");
                        Console.WriteLine($"  Body: {apiResponse.Data.Body}");
                        Console.WriteLine($"  Status: {apiResponse.Data.Status}");
                        Console.WriteLine($"  CreatedAt: {apiResponse.Data.CreatedAt}");
                        Console.WriteLine($"  SentAt: {apiResponse.Data.SentAt}");
                        Console.ResetColor();
                    }
                    else
                    {
                        Console.ForegroundColor = ConsoleColor.Yellow;
                        Console.WriteLine("Message sent, but response data format was unexpected.");
                        Console.WriteLine($"Raw Response: {responseBody}");
                        Console.ResetColor();
                    }
                }
                else
                {
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine("Failed to send message.");
                    try
                    {
                        var errorResponse = JsonSerializer.Deserialize<ApiErrorResponse>(responseBody,
                            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (errorResponse?.Error != null)
                        {
                            Console.WriteLine($"Error Code: {errorResponse.Error.Code}");
                            Console.WriteLine($"Error Message: {errorResponse.Error.Message}");
                        }
                        else
                        {
                            Console.WriteLine($"Raw Error Response: {responseBody}");
                        }
                    }
                    catch (JsonException jsonEx)
                    {
                        Console.WriteLine("Failed to parse error response.");
                        Console.WriteLine($"Raw Error Response: {responseBody}");
                        Console.WriteLine($"Parser Exception: {jsonEx.Message}");
                    }
                    Console.ResetColor();
                }
            }
            catch (HttpRequestException e)
            {
                Console.ForegroundColor = ConsoleColor.DarkRed;
                Console.WriteLine($"Request error: {e.Message}");
                if (e.InnerException != null)
                {
                    Console.WriteLine($"Inner Exception: {e.InnerException.Message}");
                }
                Console.ResetColor();
            }
            catch (Exception e)
            {
                Console.ForegroundColor = ConsoleColor.DarkRed;
                Console.WriteLine($"An unexpected error occurred: {e.Message}");
                Console.ResetColor();
            }
        }
    }

    // Wrapper for successful API responses (like {"data": ...})
    public class ApiResponse<T>
    {
        public T? Data { get; set; }
    }

    // Wrapper for API error responses (like {"error": {"message": ..., "code": ...}})
    public class ApiError
    {
        public string Message { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
    }

    public class ApiErrorResponse
    {
        public ApiError? Error { get; set; }
    }
}
