using System.Text.RegularExpressions;

namespace AiLocalShare.Core.Helpers;

public sealed record MessageSegment(bool IsCodeBlock, string Text, string Language = "");

public static partial class CodeBlockParser
{
    public const int LongMessageLineThreshold = 18;
    public const int LongMessageCharThreshold = 1200;

    [GeneratedRegex(@"```([a-zA-Z0-9_+#\-\.]*)[ \t]*\r?\n([\s\S]*?)```", RegexOptions.Compiled)]
    private static partial Regex FencedCodeRegex();

    [GeneratedRegex(@"https?://[^\s<>""'()\[\]{}]+", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    public static bool ContainsCodeBlock(string? text)
        => !string.IsNullOrEmpty(text) && text.Contains("```", StringComparison.Ordinal) && FencedCodeRegex().IsMatch(text);

    public static List<MessageSegment> Parse(string? text)
    {
        var result = new List<MessageSegment>();
        if (string.IsNullOrEmpty(text))
            return result;

        int lastIndex = 0;
        foreach (Match match in FencedCodeRegex().Matches(text))
        {
            if (match.Index > lastIndex)
            {
                string before = text[lastIndex..match.Index].Trim('\r', '\n');
                if (before.Length > 0)
                    result.Add(new MessageSegment(false, before));
            }

            string lang = match.Groups[1].Value.Trim();
            string code = match.Groups[2].Value.TrimEnd('\r', '\n');
            result.Add(new MessageSegment(true, code, lang));
            lastIndex = match.Index + match.Length;
        }

        if (lastIndex < text.Length)
        {
            string tail = text[lastIndex..].Trim('\r', '\n');
            if (tail.Length > 0)
                result.Add(new MessageSegment(false, tail));
        }

        if (result.Count == 0 && text.Length > 0)
            result.Add(new MessageSegment(false, text));

        return result;
    }

    public static bool IsLongMessage(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (text.Length > LongMessageCharThreshold) return true;

        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lines++;
                if (lines > LongMessageLineThreshold)
                    return true;
            }
        }
        return false;
    }

    public static string BuildCollapsedPreview(string text, int maxLines = 10, int maxChars = 600)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new System.Text.StringBuilder(Math.Min(text.Length, maxChars + 8));
        int lines = 1;
        for (int i = 0; i < text.Length && sb.Length < maxChars; i++)
        {
            char c = text[i];
            if (c == '\n')
            {
                lines++;
                if (lines > maxLines)
                    break;
            }
            sb.Append(c);
        }
        string trimmed = sb.ToString().TrimEnd('\r', '\n');
        return trimmed.Length < text.Length ? trimmed + "…" : trimmed;
    }

    public static List<string> ExtractUrls(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var list = new List<string>();
        foreach (Match m in UrlRegex().Matches(text))
        {
            string url = m.Value.TrimEnd('.', ',', ';', '!', '?');
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                list.Add(url);
            }
        }
        return list;
    }
}
