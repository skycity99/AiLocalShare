using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AiLocalShare.Core;
using WpfBrush = System.Windows.Media.Brush;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace AiLocalShare.App.Views;

public sealed record EmojiItem(string Glyph, string Category, string Label, string Keywords)
{
    public BitmapSource ColorIcon => ColorEmojiRenderer.Render(Glyph, 32);
}

public sealed record EmojiPickedEventArgs(string Emoji, bool SubmitImmediately, bool StayOpen);

public partial class EmojiPickerControl : WpfUserControl
{
    private static readonly IReadOnlyList<EmojiItem> Catalog =
    [
        // Smileys (40)
        new("😀", "Smileys", "開心笑臉", "smile happy grin 開心 笑"),
        new("😃", "Smileys", "大眼開心笑", "smile happy cheerful 開心"),
        new("😄", "Smileys", "眯眼歡笑", "laugh happy 歡笑"),
        new("😁", "Smileys", "露齒笑", "grin happy smile 大笑"),
        new("😆", "Smileys", "哈哈大笑", "laugh haha lol 哈哈"),
        new("😅", "Smileys", "苦笑冒汗", "sweat awkward smile 尷尬 汗"),
        new("🤣", "Smileys", "笑翻", "rofl laugh lol 笑死"),
        new("😂", "Smileys", "笑哭", "joy laugh lol haha 笑哭 哈哈"),
        new("🙂", "Smileys", "淡定微笑", "slight smile 微笑"),
        new("🙃", "Smileys", "倒立笑", "upside sarcasm 無奈"),
        new("😉", "Smileys", "眨眼", "wink 眨眼"),
        new("😊", "Smileys", "溫暖微笑", "blush warm smile 微笑"),
        new("😇", "Smileys", "天使光環", "angel innocent good 天使"),
        new("🥰", "Smileys", "愛慕微笑", "love hearts cute 喜歡"),
        new("😍", "Smileys", "愛心眼", "love heart eyes 喜歡 愛"),
        new("🤩", "Smileys", "崇拜星星眼", "star wow excited 厲害"),
        new("😘", "Smileys", "飛吻", "kiss love 飛吻"),
        new("😋", "Smileys", "吐舌好吃", "yum delicious tongue 好吃"),
        new("😜", "Smileys", "調皮吐舌", "wink tongue playful 調皮"),
        new("🤪", "Smileys", "搞怪吐舌", "zany crazy goofy 搞笑"),
        new("🤨", "Smileys", "疑惑挑眉", "skeptic hmm 疑惑"),
        new("🧐", "Smileys", "單片眼鏡研究", "monocle inspect 仔細 研究"),
        new("🤓", "Smileys", "書呆子工程師", "nerd geek glasses 眼鏡 宅"),
        new("😎", "Smileys", "墨鏡超酷", "cool sunglasses 酷"),
        new("🥳", "Smileys", "派對慶祝", "party celebrate birthday 慶祝 派對"),
        new("😏", "Smileys", "得意微笑", "smirk confident 得意"),
        new("😌", "Smileys", "安心鬆口氣", "relieved calm 安心"),
        new("😴", "Smileys", "想睡覺", "sleep tired zzz 睡 累"),
        new("🤤", "Smileys", "流口水", "drool yum 口水"),
        new("😪", "Smileys", "打瞌睡", "sleepy tired 睏"),
        new("😮‍💨", "Smileys", "呼氣放鬆", "exhale sigh phew 呼氣"),
        new("🤔", "Smileys", "思考中", "think hmm question 思考 想"),
        new("🤫", "Smileys", "噓安靜", "shush quiet secret 安靜"),
        new("🫣", "Smileys", "偷看", "peek shy 偷看"),
        new("🤯", "Smileys", "震驚炸裂", "mindblown shocked wow 震驚"),
        new("😱", "Smileys", "嚇到", "scream shock omg 嚇"),
        new("😳", "Smileys", "臉紅驚訝", "flushed shy embarrassed 害羞"),
        new("🥺", "Smileys", "水汪汪拜託", "pleading puppy eyes 拜託"),
        new("😭", "Smileys", "大哭", "cry sad tears 哭 難過"),
        new("😤", "Smileys", "衝勁加油", "angry hmph fight 加油 生氣"),

        // Gestures & People (30)
        new("👍", "Gestures", "讚", "thumbs up ok good like 讚 好"),
        new("👎", "Gestures", "倒讚", "thumbs down bad no 不好"),
        new("👌", "Gestures", "OK 手勢", "ok nice fine 好 可以"),
        new("🤌", "Gestures", "精準捏手", "pinch chef kiss 讚"),
        new("✌️", "Gestures", "YA 勝利", "victory peace yeah 勝利"),
        new("🤞", "Gestures", "祈禱好運", "luck hope cross 好運"),
        new("🤟", "Gestures", "愛你手勢", "love you rock 手勢"),
        new("🤘", "Gestures", "搖滾", "rock cool 搖滾"),
        new("👏", "Gestures", "拍手鼓掌", "clap bravo congrats 鼓掌 恭喜"),
        new("🙌", "Gestures", "歡呼舉雙手", "hooray praise 歡呼"),
        new("🫶", "Gestures", "手比愛心", "heart hands love 愛心"),
        new("🤝", "Gestures", "握手成交", "handshake deal agree 合作 握手"),
        new("🙏", "Gestures", "拜託感謝", "please thanks pray 謝謝 感謝 拜託"),
        new("💪", "Gestures", "加油力量", "strong muscle fight 加油"),
        new("👋", "Gestures", "揮手哈囉再見", "wave hi hello bye 哈囉 再見"),
        new("🤚", "Gestures", "舉手停止", "stop raised hand 停"),
        new("🖐️", "Gestures", "五指張開", "high five hand 擊掌"),
        new("🫡", "Gestures", "收到敬禮", "salute roger copy 收到 了解"),
        new("☝️", "Gestures", "注意第一", "point up one 注意"),
        new("👉", "Gestures", "往右指", "point right 這邊"),
        new("👈", "Gestures", "往左指", "point left 那邊"),
        new("👇", "Gestures", "往下看", "point down 下面"),
        new("👀", "Gestures", "看過來盯著", "eyes look watch 看 注意"),
        new("🧠", "Gestures", "大腦思考", "brain smart idea 聰明 思考"),
        new("🤦", "Gestures", "扶額無言", "facepalm oh 無奈"),
        new("🤷", "Gestures", "攤手不知道", "shrug dunno 不知道"),
        new("🙋", "Gestures", "舉手發問", "raise hand me 我"),
        new("🙇", "Gestures", "鞠躬感謝", "bow sorry thanks 感謝 抱歉"),
        new("🏃", "Gestures", "趕快奔跑", "run hurry fast 衝 快"),
        new("💃", "Gestures", "開心跳舞", "dance celebrate 開心"),

        // Celebration & Activity (24)
        new("🎉", "Celebration", "慶祝彩帶", "party tada congrats celebrate 慶祝 恭喜"),
        new("🎊", "Celebration", "彩球歡慶", "confetti party 歡慶"),
        new("🎈", "Celebration", "氣球派對", "balloon party 氣球"),
        new("🎁", "Celebration", "禮物", "gift present 禮物"),
        new("🎂", "Celebration", "生日蛋糕", "cake birthday 生日 蛋糕"),
        new("🏆", "Celebration", "獎盃第一", "trophy win champion 獎盃 成功"),
        new("🥇", "Celebration", "金牌第一", "medal gold first 第一"),
        new("🥈", "Celebration", "銀牌", "medal silver 第二"),
        new("🎯", "Celebration", "命中目標", "target bullseye goal 目標 精準"),
        new("🚀", "Celebration", "火箭起飛上線", "rocket launch ship fast 上線 起飛"),
        new("✨", "Celebration", "閃亮新完成", "sparkle magic clean 閃亮 完成"),
        new("🔥", "Celebration", "超火熱門讚", "fire hot lit awesome 火 猛"),
        new("💯", "Celebration", "一百分完美", "100 perfect full 滿分 完美"),
        new("⚡", "Celebration", "閃電快速", "lightning fast power 快 電"),
        new("💥", "Celebration", "震撼爆炸", "boom bang 炸裂"),
        new("🌟", "Celebration", "閃耀星星", "star shine 星星"),
        new("🌈", "Celebration", "彩虹好心情", "rainbow colorful 彩虹"),
        new("☀️", "Celebration", "晴朗太陽", "sun sunny bright 太陽"),
        new("🌙", "Celebration", "晚安月亮", "moon night 晚安"),
        new("🎮", "Celebration", "遊戲搖桿", "game play 遊戲"),
        new("🎵", "Celebration", "音符音樂", "music audio 音樂"),
        new("🎶", "Celebration", "快樂旋律", "music melody 旋律"),
        new("📣", "Celebration", "廣播公告", "megaphone announce 公告 廣播"),
        new("🏅", "Celebration", "榮譽獎章", "award medal 獎章"),

        // Life & Food (24)
        new("☕", "Life", "咖啡休息", "coffee break cafe 咖啡 休息"),
        new("🍵", "Life", "熱茶放鬆", "tea relax 茶"),
        new("🧋", "Life", "珍珠奶茶", "boba bubble tea 珍奶 飲料"),
        new("🍺", "Life", "啤酒下班", "beer drink 下班 喝酒"),
        new("🍻", "Life", "乾杯慶賀", "beer cheers 乾杯"),
        new("🥂", "Life", "香檳祝賀", "champagne toast 慶祝"),
        new("🍕", "Life", "披薩美食", "pizza food lunch 吃飯"),
        new("🍔", "Life", "漢堡午餐", "burger lunch 漢堡"),
        new("🍟", "Life", "薯條", "fries snack 薯條"),
        new("🍜", "Life", "熱呼呼拉麵", "ramen noodles 麵 吃飯"),
        new("🍱", "Life", "便當", "bento lunch 便當"),
        new("🍙", "Life", "飯糰", "onigiri rice 飯糰"),
        new("🍰", "Life", "草莓蛋糕", "cake dessert 甜點"),
        new("🍩", "Life", "甜甜圈", "donut snack 甜甜圈"),
        new("🍪", "Life", "餅乾", "cookie snack 餅乾"),
        new("🍎", "Life", "蘋果", "apple fruit 蘋果"),
        new("🍉", "Life", "西瓜", "watermelon summer 西瓜"),
        new("🍓", "Life", "草莓", "strawberry berry 草莓"),
        new("🐱", "Life", "可愛貓咪", "cat kitty cute 貓"),
        new("🐶", "Life", "可愛狗狗", "dog puppy cute 狗"),
        new("🦊", "Life", "狐狸", "fox 狐狸"),
        new("🐼", "Life", "熊貓", "panda 熊貓"),
        new("🚗", "Life", "開車回家", "car drive go 回家 開車"),
        new("✈️", "Life", "出差旅行", "plane travel trip 出差 旅遊"),

        // Work & Tech (24)
        new("💻", "Work", "筆記型電腦", "laptop pc computer 電腦 筆電"),
        new("🖥️", "Work", "桌上螢幕", "desktop monitor screen 螢幕"),
        new("📱", "Work", "手機", "phone mobile 手機"),
        new("⌨️", "Work", "鍵盤輸入", "keyboard type 鍵盤"),
        new("🖱️", "Work", "滑鼠點擊", "mouse click 滑鼠"),
        new("📁", "Work", "資料夾", "folder directory 資料夾"),
        new("📂", "Work", "打開資料夾", "open folder 資料夾"),
        new("📎", "Work", "迴紋針附件", "paperclip attach 檔案 附件"),
        new("📝", "Work", "筆記記錄", "note memo write 筆記"),
        new("📄", "Work", "文件檔案", "doc file 文件"),
        new("📊", "Work", "數據圖表", "chart stats report 報表 圖表"),
        new("📌", "Work", "圖釘置頂", "pin important 置頂 釘選"),
        new("🔍", "Work", "放大鏡搜尋", "search zoom find 搜尋 查看"),
        new("🔧", "Work", "扳手修復", "wrench fix tool 修理 調整"),
        new("🛠️", "Work", "開發工具", "tools build dev 工具 開發"),
        new("⚙️", "Work", "齒輪設定", "gear settings config 設定"),
        new("🐛", "Work", "Bug 臭蟲", "bug issue debug 問題 除錯"),
        new("🧪", "Work", "測試實驗", "test experiment 測試"),
        new("🛡️", "Work", "防護安全", "shield security safe 安全 防護"),
        new("🔒", "Work", "鎖頭加密", "lock encrypt secure 加密 鎖"),
        new("🔑", "Work", "金鑰權限", "key password auth 金鑰"),
        new("📹", "Work", "視訊攝影", "video camera call 視訊"),
        new("🎤", "Work", "麥克風語音", "mic microphone voice 麥克風 語音"),
        new("📡", "Work", "網路訊號", "network signal lan 連線"),

        // Symbols & Hearts (24)
        new("❤️", "Symbols", "紅愛心", "heart red love 愛心 愛"),
        new("🧡", "Symbols", "橘愛心", "heart orange 愛"),
        new("💛", "Symbols", "黃愛心", "heart yellow 愛"),
        new("💚", "Symbols", "綠愛心", "heart green 愛"),
        new("💙", "Symbols", "藍愛心", "heart blue 愛"),
        new("💜", "Symbols", "紫愛心", "heart purple 愛"),
        new("🤍", "Symbols", "純白愛心", "heart white 白愛心"),
        new("💖", "Symbols", "閃亮粉紅愛心", "sparkle heart love 愛心"),
        new("💝", "Symbols", "禮物愛心", "gift heart 愛心"),
        new("✅", "Symbols", "完成打勾", "check done ok yes 完成 對"),
        new("☑️", "Symbols", "已確認方框", "checkbox ok 確認"),
        new("❌", "Symbols", "叉叉取消", "cross no wrong cancel 錯 取消"),
        new("⭕", "Symbols", "圈圈沒問題", "circle ok 對"),
        new("⚠️", "Symbols", "警告提醒", "warn alert caution 注意 警告"),
        new("🚫", "Symbols", "禁止不可", "ban stop no 禁止"),
        new("❓", "Symbols", "疑問", "question what why 問題 問號"),
        new("❗", "Symbols", "驚嘆重要", "exclaim important alert 重要"),
        new("💡", "Symbols", "靈感點子", "idea bulb tip 點子 靈感"),
        new("🔔", "Symbols", "通知提醒", "bell notify 通知 提醒"),
        new("⏰", "Symbols", "鬧鐘時間", "clock time alarm 時間 準時"),
        new("⏳", "Symbols", "等待處理中", "hourglass wait loading 等待"),
        new("🔄", "Symbols", "重新整理同步", "refresh sync 重整 同步"),
        new("➕", "Symbols", "新增", "plus add 加"),
        new("💬", "Symbols", "訊息對話", "chat speech 對話 訊息")
    ];

    private LanMessengerEngine? _engine;
    private string _activeCategory = "All";
    private readonly System.Windows.Controls.Button[] _categoryButtons;

    public bool AllowQuickSend { get; set; } = true;

    public event Action<EmojiPickedEventArgs>? EmojiPicked;

    public EmojiPickerControl()
    {
        InitializeComponent();
        _categoryButtons = [CatRecentBtn, CatSmileysBtn, CatGesturesBtn, CatObjectsBtn, CatLifeBtn, CatWorkBtn, CatSymbolsBtn];
        RefreshList();
    }

    public void BindEngine(LanMessengerEngine? engine, bool allowQuickSend = true)
    {
        _engine = engine;
        AllowQuickSend = allowQuickSend;
        QuickSendHintText.Visibility = allowQuickSend ? Visibility.Visible : Visibility.Collapsed;
        if (_engine is not null)
            PinStayOpenBtn.IsChecked = _engine.Settings.EmojiStayOpen;
        RefreshList();
    }

    public void RefreshView()
    {
        if (_engine is not null)
            PinStayOpenBtn.IsChecked = _engine.Settings.EmojiStayOpen;
        RefreshList();
        Dispatcher.BeginInvoke(() => SearchBox.Focus());
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RefreshList();
    }

    private void OnClearSearchClicked(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    private void OnPinStayOpenClicked(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        _engine.Settings.EmojiStayOpen = PinStayOpenBtn.IsChecked == true;
        _engine.SaveSettings();
    }

    private void OnCategoryClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string cat)
        {
            _activeCategory = cat;
            if (!string.IsNullOrEmpty(SearchBox.Text))
                SearchBox.Text = string.Empty;
            else
                RefreshList();
            EmojiScroll.ScrollToTop();
        }
    }

    private void RefreshList()
    {
        string q = SearchBox.Text.Trim();

        if (!string.IsNullOrEmpty(q))
        {
            RecentSection.Visibility = Visibility.Collapsed;
            MainSectionTitle.Text = "搜尋結果";
            EmojiItems.ItemsSource = Catalog.Where(i =>
                    i.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    i.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    i.Glyph.Contains(q, StringComparison.Ordinal))
                .ToList();
        }
        else if (_activeCategory == "All")
        {
            var recentGlyphs = _engine?.Settings.RecentEmojis;
            if (recentGlyphs is { Count: > 0 })
            {
                RecentSection.Visibility = Visibility.Visible;
                var recents = new List<EmojiItem>();
                foreach (var g in recentGlyphs.Take(20))
                {
                    var match = Catalog.FirstOrDefault(c => c.Glyph == g);
                    recents.Add(match ?? new EmojiItem(g, "Recent", g, g));
                }
                RecentItems.ItemsSource = recents;
            }
            else
            {
                RecentSection.Visibility = Visibility.Collapsed;
            }

            MainSectionTitle.Text = $"全部表情 ({Catalog.Count})";
            EmojiItems.ItemsSource = Catalog;
        }
        else
        {
            RecentSection.Visibility = Visibility.Collapsed;
            MainSectionTitle.Text = _activeCategory switch
            {
                "Smileys" => "表情與情緒",
                "Gestures" => "手勢與人物",
                "Celebration" => "慶祝與活動",
                "Life" => "飲食與生活",
                "Work" => "工作與科技",
                "Symbols" => "愛心與符號",
                _ => _activeCategory
            };
            EmojiItems.ItemsSource = Catalog.Where(i => i.Category == _activeCategory).ToList();
        }

        UpdateCategoryVisualState();
    }

    private void UpdateCategoryVisualState()
    {
        bool searching = !string.IsNullOrEmpty(SearchBox.Text.Trim());
        var accent = TryFindResource("AccentBrush") as WpfBrush ?? System.Windows.Media.Brushes.DodgerBlue;
        var soft = TryFindResource("AccentSoftBrush") as WpfBrush ?? System.Windows.Media.Brushes.Transparent;
        foreach (var btn in _categoryButtons)
        {
            bool active = !searching && (btn.Tag as string) == _activeCategory;
            btn.Background = active ? soft : System.Windows.Media.Brushes.Transparent;
            btn.BorderBrush = active ? accent : System.Windows.Media.Brushes.Transparent;
            btn.BorderThickness = active ? new Thickness(0, 0, 0, 2.5) : new Thickness(0);
        }
    }

    private void OnEmojiLeftClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not EmojiItem item) return;
        bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool submit = AllowQuickSend && shiftHeld;
        EmitPicked(item.Glyph, submitImmediately: submit);
    }

    private void OnEmojiRightClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not EmojiItem item) return;
        e.Handled = true;
        EmitPicked(item.Glyph, submitImmediately: AllowQuickSend);
    }

    private void EmitPicked(string glyph, bool submitImmediately)
    {
        RecordMru(glyph);
        bool stayOpen = !submitImmediately && (_engine?.Settings.EmojiStayOpen ?? PinStayOpenBtn.IsChecked == true);
        EmojiPicked?.Invoke(new EmojiPickedEventArgs(glyph, submitImmediately, stayOpen));
    }

    private void RecordMru(string glyph)
    {
        if (_engine is null) return;
        var list = _engine.Settings.RecentEmojis;
        list.RemoveAll(x => x == glyph);
        list.Insert(0, glyph);
        if (list.Count > 20)
            list.RemoveRange(20, list.Count - 20);
        _engine.SaveSettings();
        if (_activeCategory == "All" && string.IsNullOrEmpty(SearchBox.Text))
            RefreshList();
    }

    public static void InsertInto(FrameworkElement target, string emoji)
    {
        if (target is EmojiRichTextBox rich)
            rich.InsertEmoji(emoji);
        else if (target is WpfTextBox tb)
            InsertIntoTextBox(tb, emoji);
    }

    public static void InsertIntoTextBox(WpfTextBox box, string emoji)
    {
        int start = box.SelectionStart;
        int len = box.SelectionLength;
        string current = box.Text ?? string.Empty;
        if (start < 0 || start > current.Length) start = current.Length;
        if (len < 0 || start + len > current.Length) len = 0;

        string next = current.Remove(start, len).Insert(start, emoji);
        box.Text = next;
        int caret = start + emoji.Length;
        box.SelectionStart = caret;
        box.SelectionLength = 0;
        box.Focus();
    }
}
