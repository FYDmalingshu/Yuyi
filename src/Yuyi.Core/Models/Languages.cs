namespace Yuyi.Core.Models;

public sealed record LanguageOption(string Code, string DisplayName, string EnglishName)
{
    public override string ToString() => DisplayName;
}

public static class Languages
{
    public static readonly IReadOnlyList<LanguageOption> All = new List<LanguageOption>
    {
        new("en", "英语", "English"),
        new("zh-CN", "简体中文", "Simplified Chinese"),
        new("zh-TW", "繁體中文", "Traditional Chinese"),
        new("ja", "日语", "Japanese"),
        new("ko", "韩语", "Korean"),
        new("fr", "法语", "French"),
        new("de", "德语", "German"),
        new("es", "西班牙语", "Spanish"),
        new("ru", "俄语", "Russian"),
        new("pt", "葡萄牙语", "Portuguese"),
        new("it", "意大利语", "Italian"),
        new("auto", "自动检测", "the detected source language"),
    };

    public static string EnglishName(string code) =>
        All.FirstOrDefault(x => x.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.EnglishName ?? code;

    public static string DisplayName(string code) =>
        All.FirstOrDefault(x => x.Code.Equals(code, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? code;

    public static string Iso6391(string code)
    {
        var lower = (code ?? string.Empty).Trim().ToLowerInvariant();
        if (lower.StartsWith("zh")) return "zh";
        if (lower.StartsWith("en")) return "en";
        if (lower.StartsWith("ja")) return "ja";
        if (lower.StartsWith("ko")) return "ko";
        if (lower.StartsWith("fr")) return "fr";
        if (lower.StartsWith("de")) return "de";
        if (lower.StartsWith("es")) return "es";
        if (lower.StartsWith("ru")) return "ru";
        if (lower.StartsWith("pt")) return "pt";
        if (lower.StartsWith("it")) return "it";
        return lower;
    }
}
