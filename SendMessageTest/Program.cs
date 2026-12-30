using MTCore.Models.Phone.Message;

namespace SendMessageTest
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("SMS API Client - Console Edition (Interactive)");
            Console.WriteLine("-------------------------------------------");

            Console.Write("Enter API Base URL (e.g., http://localhost:5000): ");
            string apiUrl = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(apiUrl)) apiUrl = "http://localhost:4220";

            Console.Write("Enter API Key: ");
            string apiKey = Console.ReadLine(); // Consider more secure input for production
            if (string.IsNullOrWhiteSpace(apiKey)) apiKey = Environment.GetEnvironmentVariable("MODEMTEL_API_KEY") ?? "";

            Console.Write("Enter Phone Number ID (source): ");
            string phoneNumberId = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(phoneNumberId)) phoneNumberId = "684ae6d2924dc0a793f16366";

            Console.Write("Enter Destination Phone Number (To): ");
            string to = Console.ReadLine() ?? "";

            Console.Write("Enter Message Body: ");
            string body = Console.ReadLine() ?? "";

            if (string.IsNullOrWhiteSpace(apiUrl) ||
                string.IsNullOrWhiteSpace(apiKey) ||
                string.IsNullOrWhiteSpace(phoneNumberId) ||
                string.IsNullOrWhiteSpace(to) ||
                string.IsNullOrWhiteSpace(body))
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine("\nAll fields are required. Exiting.");
                Console.ResetColor();
                return;
            }

            Console.WriteLine("\n--- Sending Message ---");
            Console.WriteLine($"API URL: {apiUrl}");
            Console.WriteLine($"API Key: ******"); // Mask API key in output
            Console.WriteLine($"Phone ID: {phoneNumberId}");
            Console.WriteLine($"To: {to}");
            Console.WriteLine($"Body: {body}");
            Console.WriteLine("---------------------------------");


            var apiService = new ApiService(apiUrl);
            var message = new MessageSendModel
            {
                PhoneNumberId = phoneNumberId,
                To = to,
                Body = body
            };

            await apiService.SendMessageAsync(apiKey, message);

            Console.WriteLine("\nPress any key to exit.");
            Console.ReadKey();
        }
    }
}
