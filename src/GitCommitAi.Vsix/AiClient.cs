using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace GitCommitAi.Vsix;

internal sealed class AiConfig
{
    public string BaseUrl;
    public string ApiKey;
    public string Model;
}

internal static class AiClient
{
    private const int MaxDiffChars = 30000;
    private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };

    public const string SystemPrompt =
        "你是 Git 提交日志撰写助手。只输出提交信息本身，不要解释、不要代码块、不要引号、不要备选方案。\n" +
        "规则（优先级最高）：\n" +
        "1. 主题行格式：feat：中文短句。类型前缀一律用 feat（修复、重构、格式调整也用 feat）；使用全角冒号\"：\"；不加 scope，不加署名后缀；长度约 10~25 字。\n" +
        "2. 主题行后空一行写正文要点：每条一行，格式\"- 中文要点\"，每条 25 字内，动词开头（新增/扩展/重构/统一/修正/强化/补充/移除/保留）。要点数量按实际改动量决定：每个独立改动写 1 条，尽量精简（一般 1~3 条，最多 6 条），不要拆分同一改动凑条数，也不要复述主题行；只有一处小改动时可省略正文，只输出主题行。\n" +
        "3. 只概括有实际效果的改动，不要臆造未出现的改动；忽略纯代码风格调整（如 using 引用顺序、命名空间排序、缩进/空行/换行/格式化、注释措辞微调等），不要把它们写成要点；如果暂存区全是这类改动，只写一条概括要点即可（如\"- 统一代码风格\"）。\n" +
        "4. 可以参考给出的仓库历史提交风格，但以上规则优先；忽略不符合规则的提交（如半角冒号、带 scope 或署名、笔误前缀、BOM 等）。\n" +
        "5. 语言为中文。";

    public static string BuildUserPrompt(string history, string stat, string diff)
    {
        var truncated = diff.Length > MaxDiffChars ? diff.Substring(0, MaxDiffChars) + "\n…（差异过长，已截断）" : diff;
        var historyText = string.IsNullOrWhiteSpace(history) ? "（无）" : history.Trim();
        return "仓库历史提交（本人最近提交）：\n" + historyText + "\n\n暂存区改动统计：\n" + (stat ?? "").Trim() + "\n\n暂存区差异：\n" + truncated + "\n\n请输出提交信息：";
    }

    public static AiConfig LoadConfig()
    {
        var overridePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GitDiffTool", "ai.json");
        return ReadOverride(overridePath) ?? ReadQoderSettings();
    }

    public static async Task<string> GenerateAsync(AiConfig cfg, string systemPrompt, string userPrompt, CancellationToken ct)
    {
        var payload = BuildPayload(cfg.Model, systemPrompt, userPrompt);
        using (var request = new HttpRequestMessage(HttpMethod.Post, cfg.BaseUrl.TrimEnd('/') + "/chat/completions"))
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + cfg.ApiKey);
            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using (var response = await Http.SendAsync(request, ct))
            {
                var body = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException("模型接口返回 " + (int)response.StatusCode + "：" + Shorten(body, 300));
                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = serializer.DeserializeObject(body) as Dictionary<string, object>;
                if (root != null && root.ContainsKey("choices"))
                {
                    var choices = root["choices"] as object[];
                    if (choices != null && choices.Length > 0)
                    {
                        var first = choices[0] as Dictionary<string, object>;
                        if (first != null)
                        {
                            var message = GetValue(first, "message") as Dictionary<string, object>;
                            if (message != null)
                            {
                                var content = GetValue(message, "content") as string;
                                if (!string.IsNullOrWhiteSpace(content)) return Cleanup(content);
                            }
                            var finish = GetValue(first, "finish_reason") as string ?? "";
                            throw new InvalidOperationException(finish == "length" ? "模型输出超过上限被截断，未返回内容" : "模型没有返回提交信息");
                        }
                    }
                }
                throw new InvalidOperationException("模型接口返回格式异常");
            }
        }
    }

    private static object GetValue(Dictionary<string, object> dict, string key)
    {
        object value;
        return dict.TryGetValue(key, out value) ? value : null;
    }

    private static AiConfig ReadOverride(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var serializer = new JavaScriptSerializer();
            var root = serializer.DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
            if (root == null) return null;
            var baseUrl = GetValue(root, "baseUrl") as string;
            var apiKey = GetValue(root, "apiKey") as string;
            var model = GetValue(root, "model") as string;
            if (!string.IsNullOrWhiteSpace(baseUrl) && !string.IsNullOrWhiteSpace(apiKey) && !string.IsNullOrWhiteSpace(model))
                return new AiConfig { BaseUrl = baseUrl.TrimEnd('/'), ApiKey = apiKey, Model = model };
        }
        catch
        {
            // 配置损坏时回落到 Qoder 配置
        }
        return null;
    }

    private static AiConfig ReadQoderSettings()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".qoder", "settings.json");
            if (!File.Exists(path)) return null;
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = serializer.DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
            if (root == null) return null;
            var providers = GetValue(root, "providers") as Dictionary<string, object>;
            if (providers == null) return null;
            var candidates = new List<AiConfig>();
            foreach (var pair in providers)
            {
                var p = pair.Value as Dictionary<string, object>;
                if (p == null) continue;
                var baseUrl = GetValue(p, "baseUrl") as string;
                var apiKey = GetValue(p, "apiKey") as string;
                if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey)) continue;
                var models = GetValue(p, "models") as object[];
                if (models == null) continue;
                foreach (var item in models)
                {
                    string id = null;
                    var s = item as string;
                    if (s != null) id = s;
                    else
                    {
                        var m = item as Dictionary<string, object>;
                        if (m != null) id = (GetValue(m, "model") ?? GetValue(m, "id") ?? GetValue(m, "name")) as string;
                    }
                    if (!string.IsNullOrWhiteSpace(id)) candidates.Add(new AiConfig { BaseUrl = baseUrl.TrimEnd('/'), ApiKey = apiKey, Model = id });
                }
            }
            if (candidates.Count == 0) return null;
            foreach (var c in candidates)
                if (c.Model == "deepseek-v4.1-flash") return c;
            foreach (var c in candidates)
                if (c.Model.IndexOf("deepseek-flash", StringComparison.OrdinalIgnoreCase) >= 0) return c;
            foreach (var c in candidates)
                if (c.Model.IndexOf("flash", StringComparison.OrdinalIgnoreCase) >= 0) return c;
            return candidates[0];
        }
        catch
        {
            return null;
        }
    }

    private static string BuildPayload(string model, string system, string user)
    {
        var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var root = new Dictionary<string, object>();
        root["model"] = model;
        root["messages"] = new object[]
        {
            new Dictionary<string, object> { { "role", "system" }, { "content", system } },
            new Dictionary<string, object> { { "role", "user" }, { "content", user } },
        };
        root["max_tokens"] = 8192;
        root["stream"] = false;
        return serializer.Serialize(root);
    }

    private static string Cleanup(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = t.IndexOf('\n');
            if (firstLineEnd >= 0) t = t.Substring(firstLineEnd + 1);
            var lastFence = t.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0) t = t.Substring(0, lastFence);
            t = t.Trim();
        }
        return t;
    }

    private static string Shorten(string text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t.Substring(0, max) + "…";
    }
}
