using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;
using WpfClipboard = System.Windows.Clipboard;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDataObject = System.Windows.DataObject;
using WpfImage = System.Windows.Controls.Image;
using WpfRichTextBox = System.Windows.Controls.RichTextBox;
using WpfSize = System.Windows.Size;

namespace AiLocalShare.App.Views;

/// <summary>
/// RichTextBox that renders all emojis inline as crisp full-color Direct2D Windows 11 bitmaps
/// while keeping plain-text BoundText binding, IME composition, Ctrl+C/V plain-text clipboard
/// fidelity, and optional shrink-to-content measurement for read-only chat bubbles.
/// Zero third-party dependencies.
/// </summary>
public sealed class EmojiRichTextBox : WpfRichTextBox
{
    public static readonly DependencyProperty BoundTextProperty = DependencyProperty.Register(
        nameof(BoundText),
        typeof(string),
        typeof(EmojiRichTextBox),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoundTextChanged));

    public static readonly DependencyProperty ShrinkToContentProperty = DependencyProperty.Register(
        nameof(ShrinkToContent),
        typeof(bool),
        typeof(EmojiRichTextBox),
        new PropertyMetadata(false));

    private bool _internalSync;
    private bool _imeActive;
    private bool _documentResetting;

    public string BoundText
    {
        get => (string)GetValue(BoundTextProperty);
        set => SetValue(BoundTextProperty, value);
    }

    public bool ShrinkToContent
    {
        get => (bool)GetValue(ShrinkToContentProperty);
        set => SetValue(ShrinkToContentProperty, value);
    }

    public string Text
    {
        get => BoundText;
        set => SetCurrentValue(BoundTextProperty, value ?? string.Empty);
    }

    public EmojiRichTextBox()
    {
        AcceptsReturn = true;
        Document = CreateCleanDocument();

        TextCompositionManager.AddPreviewTextInputStartHandler(this, (_, _) => _imeActive = true);
        TextCompositionManager.AddPreviewTextInputHandler(this, (_, _) => _imeActive = false);
        LostKeyboardFocus += (_, _) => _imeActive = false;

        WpfDataObject.AddCopyingHandler(this, OnDataObjectCopying);
        WpfDataObject.AddPastingHandler(this, OnDataObjectPasting);
    }

    private static FlowDocument CreateCleanDocument()
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            TextAlignment = TextAlignment.Left
        };
        var pStyle = new Style(typeof(Paragraph));
        pStyle.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0)));
        doc.Resources.Add(typeof(Paragraph), pStyle);
        doc.Blocks.Add(new Paragraph { Margin = new Thickness(0) });
        return doc;
    }

    private static void OnBoundTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not EmojiRichTextBox box || box._internalSync)
            return;

        box.RebuildDocumentFromText(e.NewValue as string ?? string.Empty);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == FontSizeProperty)
        {
            double fs = FontSize;
            double sz = Math.Clamp(Math.Round(fs * 1.32, 1), 15, 64);
            double bottom = -Math.Round(sz * 0.14, 1);
            foreach (var img in EnumerateInlineImages())
            {
                img.Width = sz;
                img.Height = sz;
                img.Margin = new Thickness(0.5, 0, 0.5, bottom);
            }
            if (ShrinkToContent)
                InvalidateMeasure();
        }
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        if (_internalSync || _documentResetting)
            return;

        if (!_imeActive && !IsReadOnly)
            ConvertEmojiRunsInPlace();

        SyncBoundTextFromDocument();
    }

    private void SyncBoundTextFromDocument()
    {
        string extracted = ExtractPlainText();
        if (extracted != BoundText)
        {
            _internalSync = true;
            try
            {
                SetCurrentValue(BoundTextProperty, extracted);
            }
            finally
            {
                _internalSync = false;
            }
        }
        if (ShrinkToContent)
            InvalidateMeasure();
    }

    public void InsertEmoji(string emoji)
    {
        if (string.IsNullOrEmpty(emoji) || IsReadOnly)
            return;

        _internalSync = true;
        try
        {
            if (!Selection.IsEmpty)
                Selection.Text = string.Empty;

            var caret = CaretPosition;
            var img = ColorEmojiRenderer.CreateInlineEmojiImage(emoji, FontSize, 32);
            var container = new InlineUIContainer(img, caret)
            {
                BaselineAlignment = BaselineAlignment.Center
            };
            CaretPosition = container.ElementEnd;
        }
        finally
        {
            _internalSync = false;
        }

        SyncBoundTextFromDocument();
        Focus();
    }

    public void AppendTextPreservingEmojis(string text)
    {
        if (string.IsNullOrEmpty(text) || IsReadOnly)
            return;

        _internalSync = true;
        try
        {
            if (!Selection.IsEmpty)
                Selection.Text = string.Empty;

            var caret = CaretPosition;
            var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
            var lines = normalized.Split('\n');
            for (int li = 0; li < lines.Length; li++)
            {
                if (li > 0)
                {
                    caret = caret.InsertParagraphBreak();
                }

                foreach (var (seg, isEmoji) in ColorEmojiRenderer.TokenizeText(lines[li]))
                {
                    if (isEmoji)
                    {
                        var img = ColorEmojiRenderer.CreateInlineEmojiImage(seg, FontSize, 32);
                        var uic = new InlineUIContainer(img, caret)
                        {
                            BaselineAlignment = BaselineAlignment.Center
                        };
                        caret = uic.ElementEnd;
                    }
                    else if (!string.IsNullOrEmpty(seg))
                    {
                        var run = new Run(seg, caret);
                        caret = run.ContentEnd;
                    }
                }
            }
            CaretPosition = caret;
        }
        finally
        {
            _internalSync = false;
        }

        SyncBoundTextFromDocument();
    }

    private void RebuildDocumentFromText(string text)
    {
        _documentResetting = true;
        BeginChange();
        try
        {
            Document.Blocks.Clear();
            var normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            var lines = normalized.Split('\n');
            foreach (var line in lines)
            {
                var p = new Paragraph { Margin = new Thickness(0) };
                foreach (var (seg, isEmoji) in ColorEmojiRenderer.TokenizeText(line))
                {
                    if (isEmoji)
                    {
                        var img = ColorEmojiRenderer.CreateInlineEmojiImage(seg, FontSize, 32);
                        p.Inlines.Add(new InlineUIContainer(img)
                        {
                            BaselineAlignment = BaselineAlignment.Center
                        });
                    }
                    else if (!string.IsNullOrEmpty(seg))
                    {
                        p.Inlines.Add(new Run(seg));
                    }
                }
                Document.Blocks.Add(p);
            }
        }
        finally
        {
            EndChange();
            _documentResetting = false;
        }

        if (ShrinkToContent)
            InvalidateMeasure();
    }

    private void ConvertEmojiRunsInPlace()
    {
        var toConvert = new List<(Run Run, InlineCollection Parent)>();
        foreach (var block in Document.Blocks)
        {
            if (block is Paragraph p)
                CollectEmojiRuns(p.Inlines, toConvert);
        }

        if (toConvert.Count == 0)
            return;

        _documentResetting = true;
        try
        {
            bool hasCaretInDoc = CaretPosition != null;
            int caretRunOffset = -1;
            Run? caretRun = CaretPosition?.Parent as Run;

            foreach (var (run, parent) in toConvert)
            {
                if (hasCaretInDoc && ReferenceEquals(run, caretRun) && CaretPosition != null)
                    caretRunOffset = run.ContentStart.GetOffsetToPosition(CaretPosition);

                var tokens = ColorEmojiRenderer.TokenizeText(run.Text);
                Inline? anchor = run;
                Inline? newCaretTarget = null;
                int consumedChars = 0;

                foreach (var (seg, isEmoji) in tokens)
                {
                    Inline inserted;
                    if (isEmoji)
                    {
                        var img = ColorEmojiRenderer.CreateInlineEmojiImage(seg, FontSize, 32);
                        inserted = new InlineUIContainer(img)
                        {
                            BaselineAlignment = BaselineAlignment.Center
                        };
                    }
                    else
                    {
                        inserted = new Run(seg);
                    }

                    parent.InsertAfter(anchor, inserted);
                    anchor = inserted;
                    consumedChars += seg.Length;
                    if (caretRunOffset >= 0 && newCaretTarget is null && consumedChars >= caretRunOffset)
                        newCaretTarget = inserted;
                }

                parent.Remove(run);

                if (newCaretTarget is not null)
                    CaretPosition = newCaretTarget.ElementEnd;
            }
        }
        finally
        {
            _documentResetting = false;
        }
    }

    private static void CollectEmojiRuns(InlineCollection inlines, List<(Run, InlineCollection)> acc)
    {
        foreach (var inline in inlines)
        {
            if (inline is Run r && ColorEmojiRenderer.ContainsEmoji(r.Text))
                acc.Add((r, inlines));
            else if (inline is Span sp)
                CollectEmojiRuns(sp.Inlines, acc);
        }
    }

    public string ExtractPlainText()
    {
        var sb = new StringBuilder();
        bool firstBlock = true;
        foreach (var block in Document.Blocks)
        {
            if (block is Paragraph p)
            {
                if (!firstBlock)
                    sb.Append('\n');
                firstBlock = false;
                AppendInlinePlainText(p.Inlines, sb);
            }
        }
        return sb.ToString();
    }

    private static void AppendInlinePlainText(InlineCollection inlines, StringBuilder sb)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case Run r:
                    sb.Append(r.Text);
                    break;
                case LineBreak:
                    sb.Append('\n');
                    break;
                case InlineUIContainer uic when uic.Child is WpfImage img && img.Tag is string glyph:
                    sb.Append(glyph);
                    break;
                case Span sp:
                    AppendInlinePlainText(sp.Inlines, sb);
                    break;
            }
        }
    }

    private IEnumerable<WpfImage> EnumerateInlineImages()
    {
        foreach (var block in Document.Blocks)
        {
            if (block is Paragraph p)
            {
                foreach (var inline in p.Inlines)
                {
                    if (inline is InlineUIContainer uic && uic.Child is WpfImage img)
                        yield return img;
                }
            }
        }
    }

    private void OnDataObjectCopying(object sender, DataObjectCopyingEventArgs e)
    {
        if (Selection.IsEmpty)
            return;

        string plain = ExtractSelectedPlainText();
        if (string.IsNullOrEmpty(plain))
            return;

        e.DataObject.SetData(WpfDataFormats.UnicodeText, plain, true);
        e.DataObject.SetData(WpfDataFormats.Text, plain, true);
    }

    private void OnDataObjectPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (IsReadOnly)
        {
            e.CancelCommand();
            return;
        }

        if (e.DataObject.GetDataPresent(WpfDataFormats.UnicodeText))
        {
            string? text = e.DataObject.GetData(WpfDataFormats.UnicodeText) as string;
            e.CancelCommand();
            if (!string.IsNullOrEmpty(text))
                AppendTextPreservingEmojis(text);
        }
        else if (e.DataObject.GetDataPresent(WpfDataFormats.Text))
        {
            string? text = e.DataObject.GetData(WpfDataFormats.Text) as string;
            e.CancelCommand();
            if (!string.IsNullOrEmpty(text))
                AppendTextPreservingEmojis(text);
        }
        else
        {
            e.CancelCommand();
        }
    }

    public string ExtractSelectedPlainText()
    {
        if (Selection.IsEmpty)
            return string.Empty;

        var sb = new StringBuilder();
        var ptr = Selection.Start;
        var end = Selection.End;
        bool inDoc = false;

        while (ptr is not null && ptr.CompareTo(end) < 0)
        {
            var ctx = ptr.GetPointerContext(LogicalDirection.Forward);
            if (ctx == TextPointerContext.Text)
            {
                string runText = ptr.GetTextInRun(LogicalDirection.Forward);
                int max = ptr.GetOffsetToPosition(end);
                if (runText.Length > max)
                    runText = runText[..max];
                sb.Append(runText);
                inDoc = true;
                ptr = ptr.GetPositionAtOffset(runText.Length, LogicalDirection.Forward);
                if (ptr is null) break;
                continue;
            }
            if (ctx == TextPointerContext.EmbeddedElement)
            {
                var adj = ptr.GetAdjacentElement(LogicalDirection.Forward);
                if (adj is WpfImage img && img.Tag is string glyph)
                    sb.Append(glyph);
                else if (adj is InlineUIContainer uic && uic.Child is WpfImage uicImg && uicImg.Tag is string uicGlyph)
                    sb.Append(uicGlyph);
                inDoc = true;
            }
            else if (ctx == TextPointerContext.ElementEnd)
            {
                var adjacent = ptr.GetAdjacentElement(LogicalDirection.Forward);
                if (adjacent is Paragraph && inDoc && ptr.GetNextContextPosition(LogicalDirection.Forward)?.CompareTo(end) < 0)
                    sb.Append('\n');
                else if (adjacent is LineBreak && inDoc)
                    sb.Append('\n');
            }

            ptr = ptr.GetNextContextPosition(LogicalDirection.Forward);
        }
        return sb.ToString();
    }

    protected override WpfSize MeasureOverride(WpfSize constraint)
    {
        if (!ShrinkToContent)
        {
            Document.PageWidth = double.NaN;
            return base.MeasureOverride(constraint);
        }

        double maxW = double.IsInfinity(constraint.Width) ? 554.0 : Math.Max(24.0, constraint.Width);
        double naturalW = MeasureNaturalLineWidth();
        // WPF RichTextBox's FlowDocument/TextBoxView internally reserves ~10 DIPs for horizontal
        // caret/layout margins. Give 14 DIPs (10 internal + 4 DPI/font-fallback safety) so short
        // text like "222" never wraps prematurely, wrapping only when reaching maxW (Teams style).
        const double InternalCaretOverhead = 14.0;
        double targetW = Math.Clamp(Math.Ceiling(naturalW) + InternalCaretOverhead, 24.0, maxW);
        Document.PageWidth = targetW;
        var measured = base.MeasureOverride(new WpfSize(targetW, constraint.Height));
        return new WpfSize(targetW, measured.Height);
    }

    private double MeasureNaturalLineWidth()
    {
        string text = ExtractPlainText();
        if (string.IsNullOrEmpty(text))
            return 12.0;

        double maxLineW = 0.0;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var fmtMode = TextOptions.GetTextFormattingMode(this);
        double emojiW = Math.Clamp(Math.Round(FontSize * 1.32, 1), 15, 64) + 2.0;
        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);

        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0) continue;
            double lineW = 0.0;
            foreach (var (seg, isEmoji) in ColorEmojiRenderer.TokenizeText(line))
            {
                if (isEmoji)
                {
                    lineW += emojiW;
                }
                else if (seg.Length > 0)
                {
                    var ft = new FormattedText(
                        seg,
                        CultureInfo.CurrentUICulture,
                        System.Windows.FlowDirection.LeftToRight,
                        typeface,
                        FontSize,
                        System.Windows.Media.Brushes.White,
                        null,
                        fmtMode,
                        dpi);
                    lineW += ft.WidthIncludingTrailingWhitespace;
                }
            }
            if (lineW > maxLineW)
                maxLineW = lineW;
        }
        return maxLineW;
    }
}
