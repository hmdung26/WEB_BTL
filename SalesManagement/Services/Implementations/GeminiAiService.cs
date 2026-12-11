using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using SalesManagement.Services.Interfaces;

namespace SalesManagement.Services.Implementations;

public class GeminiAiService : IGeminiAiService
{
    private const string DefaultSystemPrompt =
        "Bạn là chuyên viên tư vấn cấu hình PC và linh kiện máy tính của cửa hàng T17PC. Trả lời bằng tiếng Việt, ngắn gọn, chính xác và thân thiện.";

    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;

    public GeminiAiService(HttpClient httpClient, IConfiguration configuration)
    {
        _httpClient = httpClient;
        _configuration = configuration;
    }

    private string ApiKey =>
        Environment.GetEnvironmentVariable("GEMINI_API_KEY")
        ?? _configuration["Gemini:ApiKey"]
        ?? string.Empty;

    private string Model => _configuration["Gemini:Model"] ?? "gemini-3.8-flash";

    public Task<string> GenerateAsync(string prompt, string? systemPrompt = null)
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            return Task.FromResult(
                "Chưa cấu hình khóa Gemini API. Hãy đặt biến môi trường GEMINI_API_KEY hoặc mục Gemini:ApiKey trong appsettings.json để sử dụng tính năng AI.");
        }

        var effectiveSystemPrompt = string.IsNullOrWhiteSpace(systemPrompt)
            ? DefaultSystemPrompt
            : systemPrompt;

        return SendAsync(prompt, effectiveSystemPrompt);
    }

    private async Task<string> SendAsync(string prompt, string systemPrompt)
    {
        try
        {
            var requestBody = new
            {
                system_instruction = new
                {
                    parts = new[] { new { text = systemPrompt } }
                },
                contents = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[] { new { text = prompt } }
                    }
                }
            };

            var json = JsonSerializer.Serialize(requestBody);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");

            var url = $"v1beta/models/{Model}:generateContent?key={ApiKey}";
            using var response = await _httpClient.PostAsync(url, content);

            var responseJson = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                return $"Dịch vụ trợ lý AI tạm thời bận (mã {(int)response.StatusCode}). Quý khách vui lòng thử lại sau ít phút.";
            }

            using var doc = JsonDocument.Parse(responseJson);

            if (doc.RootElement.TryGetProperty("candidates", out var candidates) &&
                candidates.GetArrayLength() > 0 &&
                candidates[0].TryGetProperty("content", out var contentElement) &&
                contentElement.TryGetProperty("parts", out var parts) &&
                parts.GetArrayLength() > 0 &&
                parts[0].TryGetProperty("text", out var text))
            {
                return text.GetString() ?? "Hiện chưa có phản hồi phù hợp từ trợ lý AI.";
            }

            return "Hiện chưa nhận được phản hồi từ trợ lý AI. Quý khách vui lòng thử lại.";
        }
        catch (TaskCanceledException)
        {
            return "Hệ thống trợ lý AI hiện đang phản hồi chậm (quá thời gian chờ 15 giây). Quý khách vui lòng thử lại sau ít phút.";
        }
        catch (HttpRequestException)
        {
            return "Không thể kết nối đến dịch vụ trợ lý AI vào lúc này. Quý khách vui lòng kiểm tra mạng hoặc thử lại sau.";
        }
        catch (Exception)
        {
            return "Đã xảy ra sự cố tạm thời khi xử lý yêu cầu AI. Quý khách vui lòng thử lại sau ít phút.";
        }
    }
}
