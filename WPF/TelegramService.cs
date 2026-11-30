using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MultiPointAutoClicker;

public sealed record TelegramIncomingUpdate(long UpdateId, string? ChatId, string? FromId, string? Text, string? CallbackQueryId, string? CallbackData);

public static class TelegramService
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task<string?> GetLatestChatIdAsync(string token)
    {
        using var response = await Client.GetAsync("https://api.telegram.org/bot" + token + "/getUpdates");
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.GetProperty("ok").GetBoolean()) throw new InvalidOperationException(ReadError(root));
        var updates = root.GetProperty("result");
        for (var i = updates.GetArrayLength() - 1; i >= 0; i--)
        {
            var update = updates[i];
            if (update.TryGetProperty("message", out var message) && message.TryGetProperty("chat", out var chat) && chat.TryGetProperty("id", out var id)) return id.ToString();
        }
        return null;
    }

    public static async Task<List<TelegramIncomingUpdate>> GetUpdatesAsync(string token, long offset, CancellationToken cancellationToken)
    {
        var url = "https://api.telegram.org/bot" + token + "/getUpdates?timeout=20&allowed_updates=%5B%22message%22%2C%22callback_query%22%5D";
        if (offset > 0) url += "&offset=" + offset;
        using var response = await Client.GetAsync(url, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!response.IsSuccessStatusCode || !root.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException(ReadError(root));
        var result = new List<TelegramIncomingUpdate>();
        foreach (var update in root.GetProperty("result").EnumerateArray())
        {
            var updateId = update.GetProperty("update_id").GetInt64();
            if (update.TryGetProperty("callback_query", out var callback))
            {
                string? callbackId = callback.TryGetProperty("id", out var callbackIdValue) ? callbackIdValue.GetString() : null;
                string? callbackData = callback.TryGetProperty("data", out var callbackDataValue) ? callbackDataValue.GetString() : null;
                string? callbackChatId = null, callbackFromId = null;
                if (callback.TryGetProperty("message", out var callbackMessage) &&
                    callbackMessage.TryGetProperty("chat", out var callbackChat) &&
                    callbackChat.TryGetProperty("id", out var callbackChatValue))
                    callbackChatId = callbackChatValue.ToString();
                if (callback.TryGetProperty("from", out var callbackFrom) &&
                    callbackFrom.TryGetProperty("id", out var callbackFromValue))
                    callbackFromId = callbackFromValue.ToString();
                result.Add(new(updateId, callbackChatId, callbackFromId, null, callbackId, callbackData));
                continue;
            }

            if (!update.TryGetProperty("message", out var message))
            {
                result.Add(new(updateId, null, null, null, null, null));
                continue;
            }
            string? chatId = null, fromId = null, text = null;
            if (message.TryGetProperty("chat", out var chat) && chat.TryGetProperty("id", out var chatValue)) chatId = chatValue.ToString();
            if (message.TryGetProperty("from", out var from) && from.TryGetProperty("id", out var fromValue)) fromId = fromValue.ToString();
            if (message.TryGetProperty("text", out var textValue)) text = textValue.GetString();
            result.Add(new(updateId, chatId, fromId, text, null, null));
        }
        return result;
    }

    public static async Task SendControlPanelAsync(string token, string chatId)
    {
        var payload = JsonSerializer.Serialize(new
        {
            chat_id = chatId,
            text = "Пульт управления MultiPoint AutoClicker:",
            reply_markup = new
            {
                keyboard = new[]
                {
                    new[] { new { text = "▶ Запустить" }, new { text = "■ Остановить" } },
                    new[] { new { text = "ℹ Статус" } }
                },
                resize_keyboard = true,
                is_persistent = true
            }
        });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync("https://api.telegram.org/bot" + token + "/sendMessage", content);
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        if (!response.IsSuccessStatusCode || !doc.RootElement.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException(ReadError(doc.RootElement));
    }

    public static async Task SendMessageAsync(string token, string chatId, string message)
    {
        var payload = JsonSerializer.Serialize(new { chat_id = chatId, text = message });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync("https://api.telegram.org/bot" + token + "/sendMessage", content);
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        if (!response.IsSuccessStatusCode || !doc.RootElement.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException(ReadError(doc.RootElement));
    }

    public static async Task AnswerCallbackQueryAsync(string token, string callbackQueryId, string message)
    {
        var payload = JsonSerializer.Serialize(new { callback_query_id = callbackQueryId, text = message, show_alert = false });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync("https://api.telegram.org/bot" + token + "/answerCallbackQuery", content);
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        if (!response.IsSuccessStatusCode || !doc.RootElement.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException(ReadError(doc.RootElement));
    }

;

    private static string ReadError(JsonElement root) =>
        root.TryGetProperty("description", out var d) ? d.GetString() ?? "Ошибка Telegram." : "Не удалось связаться с Telegram.";
}
