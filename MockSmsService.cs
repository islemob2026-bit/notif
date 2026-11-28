using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

/// <summary>
/// Mock SMS service that simulates sending an OTP via SMS.
/// Replace with Twilio, AWS SNS, or your preferred provider in production.
/// </summary>
public class MockSmsService
{
    /// <summary>
    /// Sends an SMS with the given message to the specified phone number.
    /// </summary>
    /// <param name="phone">Normalized phone number (e.g., "14155551234").</param>
    /// <param name="message">The OTP message to send.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task SendSmsAsync(string phone, string message)
    {
        // Simulate network latency
        await Task.Delay(50);

        // In a real implementation, integrate with:
        // - Twilio: var client = new TwilioRestClient(accountSid, authToken);
        // - AWS SNS: Publish to a topic
        // - etc.

        // For now, just log the SMS details
        // Console.WriteLine($"[SMS to {phone}]: {message}");
    }
}