using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;

namespace AiLocalShare.App.Views;

/// <summary>
/// Zero-dependency lightweight syntax highlighter for fenced code blocks in chat bubbles.
/// Adapts palette automatically between dark and light themes.
/// </summary>
public static partial class LightweightSyntaxHighlighter
{
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "using", "namespace", "class", "struct", "record", "interface", "enum", "public", "private",
        "protected", "internal", "static", "readonly", "const", "sealed", "abstract", "virtual",
        "override", "async", "await", "return", "if", "else", "switch", "case", "default", "break",
        "continue", "for", "foreach", "while", "do", "try", "catch", "finally", "throw", "new",
        "var", "void", "bool", "int", "long", "double", "float", "decimal", "string", "char", "object",
        "null", "true", "false", "this", "base", "in", "out", "ref", "is", "as", "not", "and", "or",
        "def", "import", "from", "elif", "lambda", "with", "yield", "pass", "None", "True", "False",
        "function", "let", "export", "typeof", "undefined", "select", "where", "insert", "into",
        "values", "update", "set", "delete", "create", "table", "join", "on", "order", "by", "limit",
        "param", "begin", "process", "end", "foreach-object", "where-object", "write-host"
    };

    [GeneratedRegex(
        @"(?<comment>//[^\r\n]*|#[^\r\n]*|--[^\r\n]*|/\*[\s\S]*?\*/|<!--[\s\S]*?-->)" +
        @"|(?<string>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*')" +
        @"|(?<tag></?[a-zA-Z][\w:\-\.]*|\s/?>)" +
        @"|(?<number>\b0x[0-9a-fA-F]+\b|\b\d+(?:\.\d+)?\b)" +
        @"|(?<word>\b[a-zA-Z_][\w\-]*\b)",
        RegexOptions.Compiled)]
    private static partial Regex TokenRegex();

    public static FlowDocument BuildDocument(string code, string language, bool isDarkTheme, double fontSize = 12.5)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Code, Consolas, Courier New"),
            FontSize = Math.Max(10.5, fontSize - 0.5)
        };

        var normalBrush = MakeBrush(isDarkTheme ? (229, 231, 235) : (30, 41, 59));
        var keywordBrush = MakeBrush(isDarkTheme ? (147, 197, 253) : (29, 78, 216));
        var stringBrush = MakeBrush(isDarkTheme ? (134, 239, 172) : (21, 128, 61));
        var commentBrush = MakeBrush(isDarkTheme ? (148, 163, 184) : (100, 116, 139));
        var numberBrush = MakeBrush(isDarkTheme ? (253, 186, 116) : (194, 65, 12));
        var tagBrush = MakeBrush(isDarkTheme ? (103, 232, 249) : (14, 116, 144));

        var para = new Paragraph { Margin = new Thickness(0), LineHeight = double.NaN };
        bool isJson = language.Equals("json", StringComparison.OrdinalIgnoreCase);

        int lastIdx = 0;
        foreach (Match m in TokenRegex().Matches(code))
        {
            if (m.Index > lastIdx)
                para.Inlines.Add(new Run(code[lastIdx..m.Index]) { Foreground = normalBrush });

            var run = new Run(m.Value);
            if (m.Groups["comment"].Success && !isJson)
                run.Foreground = commentBrush;
            else if (m.Groups["string"].Success)
                run.Foreground = stringBrush;
            else if (m.Groups["tag"].Success)
                run.Foreground = tagBrush;
            else if (m.Groups["number"].Success)
                run.Foreground = numberBrush;
            else if (m.Groups["word"].Success && Keywords.Contains(m.Value))
                run.Foreground = keywordBrush;
            else
                run.Foreground = normalBrush;

            para.Inlines.Add(run);
            lastIdx = m.Index + m.Length;
        }

        if (lastIdx < code.Length)
            para.Inlines.Add(new Run(code[lastIdx..]) { Foreground = normalBrush });

        doc.Blocks.Add(para);
        return doc;
    }

    private static SolidColorBrush MakeBrush((int R, int G, int B) c)
    {
        var b = new SolidColorBrush(WpfColor.FromRgb((byte)c.R, (byte)c.G, (byte)c.B));
        b.Freeze();
        return b;
    }
}
