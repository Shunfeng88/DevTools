using System.Text;
using System.Text.Json;

namespace GitDiffTool;

internal sealed record AiConfig(string BaseUrl, string ApiKey, string Model);

internal static class AiClient
{
    private const int MaxDiffChars = 30000;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };

    public const string SystemPrompt = """
        你是 Git 提交日志撰写助手。只输出提交信息本身，不要解释、不要代码块、不要引号、不要备选方案。
        规则（优先级最高）：
        1. 主题行格式：feat：中文短句。类型前缀一律用 feat（修复、重构、格式调整也用 feat）；使用全角冒号"："；不加 scope，不加署名后缀；长度约 10~25 字。
        2. 主题行后空一行写正文要点：每条一行，格式"- 中文要点"，每条 25 字内，动词开头（新增/扩展/重构/统一/修正/强化/补充/移除/保留）。要点数量按实际改动量决定：每个独立改动写 1 条，尽量精简（一般 1~3 条，最多 6 条），不要拆分同一改动凑条数，也不要复述主题行；只有一处小改动时可省略正文，只输出主题行。
        3. 只概括有实际效果的改动，不要臆造未出现的改动；忽略纯代码风格调整（如 using 引用顺序、命名空间排序、缩进/空行/换行/格式化、注释措辞微调等），不要把它们写成要点；如果暂存区全是这类改动，只写一条概括要点即可（如"- 统一代码风格"）。
        4. 可以参考给出的仓库历史提交风格，但以上规则优先；忽略不符合规则的提交（如半角冒号、带 scope 或署名、笔误前缀、BOM 等）。
        5. 语言为中文。
        """;

    public static string BuildUserPrompt(string history, string stat, string diff)
    {
        var truncated = diff.Length > MaxDiffChars ? diff[..MaxDiffChars] + "\n…（差异过长，已截断）" : diff;
        var historyText = string.IsNullOrWhiteSpace(history) ? "（无）" : history.Trim();
        return $"仓库历史提交（本人最近提交）：\n{historyText}\n\n暂存区改动统计：\n{stat.Trim()}\n\n暂存区差异：\n{truncated}\n\n请输出提交信息：";
    }

    public static AiConfig? LoadConfig()
    {
        var overridePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitDiffTool", "ai.json");
        return ReadOverride(overridePath) ?? ReadQoderSettings();
    }

    public static async Task<string> GenerateAsync(AiConfig cfg, string systemPrompt, string userPrompt, CancellationToken ct)
    {
        var payload = BuildPayload(cfg.Model, systemPrompt, userPrompt);
        using var request = new HttpRequestMessage(HttpMethod.Post, cfg.BaseUrl + "/chat/completions");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + cfg.ApiKey);
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await Http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"模型接口返回 {(int)response.StatusCode}：{Shorten(body, 300)}");
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            var first = choices[0];
            if (first.TryGetProperty("message", out var message)
                && message.TryGetProperty("content", out var content)
                && content.ValueKind == JsonValueKind.String)
            {
                var text = content.GetString();
                if (!string.IsNullOrWhiteSpace(text)) return Cleanup(text);
            }
            var finishReason = first.TryGetProperty("finish_reason", out var fr) ? fr.ToString() : "";
            throw new InvalidOperationException(finishReason == "length" ? "模型输出超过上限被截断，未返回内容" : "模型没有返回提交信息");
        }
        throw new InvalidOperationException("模型接口返回格式异常");
    }

    private static AiConfig? ReadOverride(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var baseUrl = GetString(root, "baseUrl");
            var apiKey = GetString(root, "apiKey");
            var model = GetString(root, "model");
            if (!string.IsNullOrWhiteSpace(baseUrl) && !string.IsNullOrWhiteSpace(apiKey) && !string.IsNullOrWhiteSpace(model))
                return new AiConfig(baseUrl.TrimEnd('/'), apiKey, model);
        }
        catch
        {
            // 配置损坏时回落到 Qoder 配置
        }
        return null;
    }

    private static AiConfig? ReadQoderSettings()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".qoder", "settings.json");
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("providers", out var providers) || providers.ValueKind != JsonValueKind.Object) return null;
            var candidates = new List<AiConfig>();
            foreach (var provider in providers.EnumerateObject())
            {
                var p = provider.Value;
                if (p.ValueKind != JsonValueKind.Object) continue;
                var baseUrl = GetString(p, "baseUrl");
                var apiKey = GetString(p, "apiKey");
                if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey)) continue;
                if (!p.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) continue;
                foreach (var m in models.EnumerateArray())
                {
                    var id = m.ValueKind == JsonValueKind.String
                        ? m.GetString()
                        : m.ValueKind == JsonValueKind.Object ? GetString(m, "model") ?? GetString(m, "id") ?? GetString(m, "name") : null;
                    if (!string.IsNullOrWhiteSpace(id)) candidates.Add(new AiConfig(baseUrl.TrimEnd('/'), apiKey, id));
                }
            }
            if (candidates.Count == 0) return null;
            return candidates.FirstOrDefault(c => c.Model == "deepseek-v4.1-flash")
                ?? candidates.FirstOrDefault(c => c.Model.Contains("deepseek-flash", StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault(c => c.Model.Contains("flash", StringComparison.OrdinalIgnoreCase))
                ?? candidates[0];
        }
        catch
        {
            return null;
        }
    }

    private static string? GetString(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string BuildPayload(string model, string system, string user)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("model", model);
            w.WriteStartArray("messages");
            w.WriteStartObject();
            w.WriteString("role", "system");
            w.WriteString("content", system);
            w.WriteEndObject();
            w.WriteStartObject();
            w.WriteString("role", "user");
            w.WriteString("content", user);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteNumber("max_tokens", 8192);
            w.WriteBoolean("stream", false);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string Cleanup(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = t.IndexOf('\n');
            if (firstLineEnd >= 0) t = t[(firstLineEnd + 1)..];
            var lastFence = t.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0) t = t[..lastFence];
            t = t.Trim();
        }
        return t;
    }

    private static string Shorten(string text, int max)
    {
        var t = text.Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }
}
