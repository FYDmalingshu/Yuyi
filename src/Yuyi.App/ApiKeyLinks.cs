using System.Diagnostics;
using System.Windows;

namespace Yuyi.App;

/// <summary>Official pages only. A vendor key must never be sent to a different vendor's endpoint.</summary>
public static class ApiKeyLinks
{
    public static string? UrlFor(string? engineId) => (engineId ?? "").ToLowerInvariant() switch
    {
        "deepseek-asr" or "deepseek-chat" or "deepseek-tts" => "https://platform.deepseek.com/api_keys",
        "deepl" => "https://www.deepl.com/your-account/keys",
        "openrouter-chat" => "https://openrouter.ai/keys",
        "baidu" => "https://fanyi-api.baidu.com/",
        "youdao" => "https://ai.youdao.com/",
        "google-cloud" => "https://console.cloud.google.com/apis/credentials",
        "openai-asr" or "openai-chat" or "openai-tts" => "https://platform.openai.com/api-keys",
        _ => null,
    };

    public static string TooltipFor(string? engineId) => (engineId ?? "").ToLowerInvariant() switch
    {
        "openai-asr" or "openai-chat" or "openai-tts" =>
            "默认打开 OpenAI 官方 API Key 页。如果你选的是 Groq、硅基流动或其他兼容服务，请到对应服务商官网申请 Key。",
        "baidu" => "打开百度翻译开放平台，申请 APP ID 和密钥。",
        "youdao" => "打开有道智云，申请应用 ID 和密钥。",
        "deepl" => "打开 DeepL 账号的 API Key 页面。",
        "openrouter-chat" => "打开 OpenRouter 的 API Keys 页面。",
        "google-cloud" => "打开 Google Cloud 凭据页面。",
        _ => "打开服务商官方页面申请 API Key。",
    };

    public static void Open(Window? owner, string? engineId)
    {
        var url = UrlFor(engineId);
        if (url is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "无法打开浏览器，请手动访问：" + url + "\n\n" + ex.Message, "获取 API Key",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
