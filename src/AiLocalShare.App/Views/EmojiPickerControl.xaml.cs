using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiLocalShare.App.Localization;
using AiLocalShare.Core;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace AiLocalShare.App.Views;

public sealed record EmojiItem(string Glyph, string Category, string Label, string Keywords, bool SupportsSkinTone = false)
{
    public BitmapSource ColorIcon => ColorEmojiRenderer.Render(Glyph, 48);
}

public sealed record EmojiPickedEventArgs(string Emoji, bool SubmitImmediately, bool StayOpen);

public partial class EmojiPickerControl : WpfUserControl
{
    private static readonly IReadOnlyList<EmojiItem> Catalog =
    [
        // Smileys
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
        new("🤑", "Smileys", "發財錢眼", "money rich dollar 賺錢 發財"),
        new("🤨", "Smileys", "疑惑挑眉", "skeptic hmm 疑惑"),
        new("🧐", "Smileys", "單片眼鏡研究", "monocle inspect 仔細 研究"),
        new("🤓", "Smileys", "書呆子工程師", "nerd geek glasses 眼鏡 宅"),
        new("😎", "Smileys", "墨鏡超酷", "cool sunglasses 酷"),
        new("🥳", "Smileys", "派對慶祝", "party celebrate birthday 慶祝 派對"),
        new("😏", "Smileys", "得意微笑", "smirk confident 得意"),
        new("😌", "Smileys", "安心鬆口氣", "relieved calm 安心"),
        new("😴", "Smileys", "想睡覺", "sleep tired zzz 睡 累"),
        new("🤤", "Smileys", "流口水", "drool yum 口水"),
        new("🤢", "Smileys", "噁心想吐", "sick nauseated gross 噁心"),
        new("😮", "Smileys", "驚訝張嘴", "wow surprised oh omg 驚訝"),
        new("🙄", "Smileys", "翻白眼", "eyeroll whatever 無言"),
        new("😐", "Smileys", "面無表情", "neutral poker 淡定"),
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

        // Gestures
        new("👍", "Gestures", "讚", "thumbs up ok good like 讚 好", SupportsSkinTone: true),
        new("👎", "Gestures", "倒讚", "thumbs down bad no 不好", SupportsSkinTone: true),
        new("👌", "Gestures", "OK 手勢", "ok nice fine 好 可以", SupportsSkinTone: true),
        new("🤌", "Gestures", "精準捏手", "pinch chef kiss 讚", SupportsSkinTone: true),
        new("✌️", "Gestures", "YA 勝利", "victory peace yeah 勝利", SupportsSkinTone: true),
        new("🤞", "Gestures", "祈禱好運", "luck hope cross 好運", SupportsSkinTone: true),
        new("🤟", "Gestures", "愛你手勢", "love you rock 手勢", SupportsSkinTone: true),
        new("🤘", "Gestures", "搖滾", "rock cool 搖滾", SupportsSkinTone: true),
        new("👏", "Gestures", "拍手鼓掌", "clap bravo congrats 鼓掌 恭喜", SupportsSkinTone: true),
        new("🙌", "Gestures", "歡呼舉雙手", "hooray praise 歡呼", SupportsSkinTone: true),
        new("🫶", "Gestures", "手比愛心", "heart hands love 愛心", SupportsSkinTone: true),
        new("🤝", "Gestures", "握手成交", "handshake deal agree 合作 握手"),
        new("🙏", "Gestures", "拜託感謝", "please thanks pray 謝謝 感謝 拜託", SupportsSkinTone: true),
        new("💪", "Gestures", "加油力量", "strong muscle fight 加油", SupportsSkinTone: true),
        new("👋", "Gestures", "揮手哈囉再見", "wave hi hello bye 哈囉 再見", SupportsSkinTone: true),
        new("🤚", "Gestures", "舉手停止", "stop raised hand 停", SupportsSkinTone: true),
        new("🖐️", "Gestures", "五指張開", "high five hand 擊掌", SupportsSkinTone: true),
        new("🫡", "Gestures", "收到敬禮", "salute roger copy 收到 了解"),
        new("☝️", "Gestures", "注意第一", "point up one 注意", SupportsSkinTone: true),
        new("👉", "Gestures", "往右指", "point right 這邊", SupportsSkinTone: true),
        new("👈", "Gestures", "往左指", "point left 那邊", SupportsSkinTone: true),
        new("👇", "Gestures", "往下看", "point down 下面", SupportsSkinTone: true),
        new("🤜", "Gestures", "右拳碰拳", "fist bump right 碰拳", SupportsSkinTone: true),
        new("🤛", "Gestures", "左拳碰拳", "fist bump left 碰拳", SupportsSkinTone: true),

        // People
        new("👀", "People", "看過來盯著", "eyes look watch 看 注意"),
        new("🧠", "People", "大腦思考", "brain smart idea 聰明 思考"),
        new("🤦", "People", "扶額無言", "facepalm oh 無奈", SupportsSkinTone: true),
        new("🤷", "People", "攤手不知道", "shrug dunno 不知道", SupportsSkinTone: true),
        new("🙋", "People", "舉手發問", "raise hand me 我", SupportsSkinTone: true),
        new("🙇", "People", "鞠躬感謝", "bow sorry thanks 感謝 抱歉", SupportsSkinTone: true),
        new("🏃", "People", "趕快奔跑", "run hurry fast 衝 快", SupportsSkinTone: true),
        new("💃", "People", "開心跳舞", "dance celebrate 開心", SupportsSkinTone: true),
        new("🕺", "People", "熱舞", "dance party 跳舞", SupportsSkinTone: true),
        new("🧑‍💻", "People", "工程師", "dev coder work 工程師 寫程式"),
        new("🎉", "People", "慶祝", "celebrate party 慶祝"),
        new("👏", "People", "鼓掌", "applause clap 鼓掌", SupportsSkinTone: true),

        // Animals & Nature
        new("🐱", "Animals", "可愛貓咪", "cat kitty cute 貓"),
        new("🐶", "Animals", "可愛狗狗", "dog puppy cute 狗"),
        new("🦊", "Animals", "狐狸", "fox 狐狸"),
        new("🐼", "Animals", "熊貓", "panda 熊貓"),
        new("🐻", "Animals", "熊熊", "bear 熊"),
        new("🐧", "Animals", "企鵝", "penguin 企鵝"),
        new("🐑", "Animals", "綿羊", "sheep wool 羊"),
        new("🐸", "Animals", "青蛙", "frog 青蛙"),
        new("🦁", "Animals", "獅子", "lion 獅子"),
        new("🐯", "Animals", "老虎", "tiger 老虎"),
        new("🐰", "Animals", "兔子", "rabbit bunny 兔"),
        new("🦉", "Animals", "貓頭鷹", "owl 貓頭鷹"),
        new("🔥", "Animals", "超火熱門讚", "fire hot lit awesome 火 猛"),
        new("🌈", "Animals", "彩虹好心情", "rainbow colorful 彩虹"),
        new("☀️", "Animals", "晴朗太陽", "sun sunny bright 太陽"),
        new("🌙", "Animals", "晚安月亮", "moon night 晚安"),
        new("🌟", "Animals", "閃耀星星", "star shine 星星"),
        new("⚡", "Animals", "閃電快速", "lightning fast power 快 電"),

        // Food & Drink
        new("☕", "Food", "咖啡休息", "coffee break cafe 咖啡 休息"),
        new("🍵", "Food", "熱茶放鬆", "tea relax 茶"),
        new("🧋", "Food", "珍珠奶茶", "boba bubble tea 珍奶 飲料"),
        new("🍺", "Food", "啤酒下班", "beer drink 下班 喝酒"),
        new("🍻", "Food", "乾杯慶賀", "beer cheers 乾杯"),
        new("🥂", "Food", "香檳祝賀", "champagne toast 慶祝"),
        new("🍕", "Food", "披薩美食", "pizza food lunch 吃飯"),
        new("🍔", "Food", "漢堡午餐", "burger lunch 漢堡"),
        new("🍟", "Food", "薯條", "fries snack 薯條"),
        new("🍜", "Food", "熱呼呼拉麵", "ramen noodles 麵 吃飯"),
        new("🍱", "Food", "便當", "bento lunch 便當"),
        new("🍙", "Food", "飯糰", "onigiri rice 飯糰"),
        new("🍰", "Food", "草莓蛋糕", "cake dessert 甜點"),
        new("🍩", "Food", "甜甜圈", "donut snack 甜甜圈"),
        new("🍪", "Food", "餅乾", "cookie snack 餅乾"),
        new("🍎", "Food", "蘋果", "apple fruit 蘋果"),
        new("🍉", "Food", "西瓜", "watermelon summer 西瓜"),
        new("🍓", "Food", "草莓", "strawberry berry 草莓"),

        // Travel & Places
        new("🚗", "Travel", "開車回家", "car drive go 回家 開車"),
        new("✈️", "Travel", "出差旅行", "plane travel trip 出差 旅遊"),
        new("🚀", "Travel", "火箭起飛上線", "rocket launch ship fast 上線 起飛"),
        new("🏢", "Travel", "辦公室公司", "office building work 公司 辦公室"),
        new("🏠", "Travel", "家", "home house 家"),
        new("🏨", "Travel", "飯店", "hotel 飯店"),
        new("🚆", "Travel", "高鐵火車", "train 火車"),
        new("🚌", "Travel", "公車", "bus 公車"),
        new("🛵", "Travel", "機車", "scooter 機車"),
        new("🚢", "Travel", "輪船", "ship 船"),
        new("🗺️", "Travel", "地圖", "map 地圖"),
        new("🌍", "Travel", "地球", "earth world 地球"),

        // Objects & Work
        new("💻", "Objects", "筆記型電腦", "laptop pc computer 電腦 筆電"),
        new("🖥️", "Objects", "桌上螢幕", "desktop monitor screen 螢幕"),
        new("📱", "Objects", "手機", "phone mobile 手機"),
        new("⌨️", "Objects", "鍵盤輸入", "keyboard type 鍵盤"),
        new("🖱️", "Objects", "滑鼠點擊", "mouse click 滑鼠"),
        new("📁", "Objects", "資料夾", "folder directory 資料夾"),
        new("📂", "Objects", "打開資料夾", "open folder 資料夾"),
        new("📎", "Objects", "迴紋針附件", "paperclip attach 檔案 附件"),
        new("📝", "Objects", "筆記記錄", "note memo write 筆記"),
        new("📄", "Objects", "文件檔案", "doc file 文件"),
        new("📊", "Objects", "數據圖表", "chart stats report 報表 圖表"),
        new("📌", "Objects", "圖釘置頂", "pin important 置頂 釘選"),
        new("🔍", "Objects", "放大鏡搜尋", "search zoom find 搜尋 查看"),
        new("🔧", "Objects", "扳手修復", "wrench fix tool 修理 調整"),
        new("🛠️", "Objects", "開發工具", "tools build dev 工具 開發"),
        new("⚙️", "Objects", "齒輪設定", "gear settings config 設定"),
        new("🐛", "Objects", "Bug 臭蟲", "bug issue debug 問題 除錯"),
        new("🧪", "Objects", "測試實驗", "test experiment 測試"),
        new("🛡️", "Objects", "防護安全", "shield security safe 安全 防護"),
        new("🔒", "Objects", "鎖頭加密", "lock encrypt secure 加密 鎖"),
        new("🔑", "Objects", "金鑰權限", "key password auth 金鑰"),
        new("📹", "Objects", "視訊攝影", "video camera call 視訊"),
        new("🎤", "Objects", "麥克風語音", "mic microphone voice 麥克風 語音"),
        new("💡", "Objects", "靈感點子", "idea bulb tip 點子 靈感"),

        // Activities & Celebration
        new("🎉", "Activities", "慶祝彩帶", "party tada congrats celebrate 慶祝 恭喜"),
        new("🎊", "Activities", "彩球歡慶", "confetti party 歡慶"),
        new("🎈", "Activities", "氣球派對", "balloon party 氣球"),
        new("🎁", "Activities", "禮物", "gift present 禮物"),
        new("🎂", "Activities", "生日蛋糕", "cake birthday 生日 蛋糕"),
        new("🏆", "Activities", "獎盃第一", "trophy win champion 獎盃 成功"),
        new("🥇", "Activities", "金牌第一", "medal gold first 第一"),
        new("🥈", "Activities", "銀牌", "medal silver 第二"),
        new("🎯", "Activities", "命中目標", "target bullseye goal 目標 精準"),
        new("✨", "Activities", "閃亮新完成", "sparkle magic clean 閃亮 完成"),
        new("💥", "Activities", "震撼爆炸", "boom bang 炸裂"),
        new("🎮", "Activities", "遊戲搖桿", "game play 遊戲"),
        new("⚽", "Activities", "足球運動", "soccer ball sport 足球 運動"),
        new("🏀", "Activities", "籃球", "basketball sport 籃球"),
        new("🎵", "Activities", "音符音樂", "music audio 音樂"),
        new("🎶", "Activities", "快樂旋律", "music melody 旋律"),
        new("📣", "Activities", "廣播公告", "megaphone announce 公告 廣播"),
        new("🏅", "Activities", "榮譽獎章", "award medal 獎章"),

        // Symbols & Hearts
        new("❤️", "Symbols", "紅愛心", "heart red love 愛心 愛"),
        new("🧡", "Symbols", "橘愛心", "heart orange 愛"),
        new("💛", "Symbols", "黃愛心", "heart yellow 愛"),
        new("💚", "Symbols", "綠愛心", "heart green 愛"),
        new("💙", "Symbols", "藍愛心", "heart blue 愛"),
        new("💜", "Symbols", "紫愛心", "heart purple 愛"),
        new("🤍", "Symbols", "純白愛心", "heart white 白愛心"),
        new("💖", "Symbols", "閃亮粉紅愛心", "sparkle heart love 愛心"),
        new("💝", "Symbols", "禮物愛心", "gift heart 愛心"),
        new("💯", "Symbols", "一百分完美", "100 perfect full 滿分 完美"),
        new("🆗", "Symbols", "OK 按鈕", "ok yes good 好 可以"),
        new("✅", "Symbols", "完成打勾", "check done ok yes 完成 對"),
        new("☑️", "Symbols", "已確認方框", "checkbox ok 確認"),
        new("❌", "Symbols", "叉叉取消", "cross no wrong cancel 錯 取消"),
        new("⭕", "Symbols", "圈圈沒問題", "circle ok 對"),
        new("⚠️", "Symbols", "警告提醒", "warn alert caution 注意 警告"),
        new("🚫", "Symbols", "禁止不可", "ban stop no 禁止"),
        new("❓", "Symbols", "疑問", "question what why 問題 問號"),
        new("❗", "Symbols", "驚嘆重要", "exclaim important alert 重要"),
        new("🔔", "Symbols", "通知提醒", "bell notify 通知 提醒"),
        new("⏰", "Symbols", "鬧鐘時間", "clock time alarm 時間 準時"),
        new("⏳", "Symbols", "等待處理中", "hourglass wait loading 等待"),
        new("🔄", "Symbols", "重新整理同步", "refresh sync 重整 同步"),
        new("💬", "Symbols", "訊息對話", "chat speech 對話 訊息")
    ];

    private static readonly string[] SkinToneModifiers = ["🏻", "🏼", "🏽", "🏾", "🏿"];

    private LanMessengerEngine? _engine;
    private string _activeCategory = "Recent";
    private string _skinTone = string.Empty;
    private bool _isReactionMode;
    private readonly System.Windows.Controls.Button[] _categoryButtons;

    public bool AllowQuickSend { get; set; } = true;
    public bool IsReactionMode => _isReactionMode;

    public event Action<EmojiPickedEventArgs>? EmojiPicked;

    public EmojiPickerControl()
    {
        InitializeComponent();
        _categoryButtons =
        [
            CatRecentBtn, CatSmileysBtn, CatGesturesBtn, CatPeopleBtn, CatAnimalsBtn,
            CatFoodBtn, CatTravelBtn, CatObjectsBtn, CatActivitiesBtn, CatSymbolsBtn
        ];
        UpdateSkinToneDot();
        RefreshList();
    }

    public void BindEngine(LanMessengerEngine? engine, bool allowQuickSend = true, bool isReactionMode = false)
    {
        _engine = engine;
        _isReactionMode = isReactionMode;
        AllowQuickSend = !isReactionMode && allowQuickSend;

        QuickSendHintText.Visibility = (!isReactionMode && allowQuickSend) ? Visibility.Visible : Visibility.Collapsed;
        PinStayOpenBtn.Visibility = isReactionMode ? Visibility.Collapsed : Visibility.Visible;

        if (_engine is not null)
        {
            PinStayOpenBtn.IsChecked = _engine.Settings.EmojiStayOpen;
            _skinTone = _engine.Settings.DefaultEmojiSkinTone ?? string.Empty;
        }
        UpdateSkinToneDot();
        RefreshList();
    }

    public void RefreshView()
    {
        if (_engine is not null)
        {
            PinStayOpenBtn.IsChecked = _engine.Settings.EmojiStayOpen;
            _skinTone = _engine.Settings.DefaultEmojiSkinTone ?? string.Empty;
        }
        if (!string.IsNullOrEmpty(SearchBox.Text))
            SearchBox.Text = string.Empty;
        _activeCategory = "Recent";
        UpdateSkinToneDot();
        RefreshList();
        EmojiScroll.ScrollToTop();
        Dispatcher.BeginInvoke(() => SearchBox.Focus());
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchIconPath.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RefreshList();
    }

    private void OnClearSearchClicked(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    private void OnSkinToneBtnClicked(object sender, RoutedEventArgs e)
    {
        SkinTonePopup.IsOpen = !SkinTonePopup.IsOpen;
    }

    private void OnSkinToneSelected(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn) return;
        _skinTone = btn.Tag as string ?? string.Empty;
        SkinTonePopup.IsOpen = false;
        if (_engine is not null)
        {
            _engine.Settings.DefaultEmojiSkinTone = _skinTone;
            _engine.SaveSettings();
        }
        UpdateSkinToneDot();
        RefreshList();
    }

    private void UpdateSkinToneDot()
    {
        if (string.IsNullOrEmpty(_skinTone))
        {
            ActiveSkinToneDot.Visibility = Visibility.Collapsed;
            return;
        }
        var hex = _skinTone switch
        {
            "🏻" => "#FADCBC",
            "🏼" => "#E0BB95",
            "🏽" => "#BF8F68",
            "🏾" => "#9B643D",
            "🏿" => "#594539",
            _ => "#FFCC22"
        };
        ActiveSkinToneDot.Fill = new SolidColorBrush((WpfColor)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        ActiveSkinToneDot.Visibility = Visibility.Visible;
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

    private static string StripSkinTone(string glyph)
    {
        foreach (var mod in SkinToneModifiers)
            glyph = glyph.Replace(mod, string.Empty, StringComparison.Ordinal);
        return glyph;
    }

    private string ApplySkinTone(string glyph, bool supportsSkinTone)
    {
        if (!supportsSkinTone || string.IsNullOrEmpty(_skinTone))
            return glyph;
        string clean = StripSkinTone(glyph);
        if (clean.EndsWith('\uFE0F'))
            clean = clean[..^1];
        return clean + _skinTone;
    }

    private EmojiItem WithSkinTone(EmojiItem item) =>
        item.SupportsSkinTone && !string.IsNullOrEmpty(_skinTone)
            ? item with { Glyph = ApplySkinTone(item.Glyph, true) }
            : item;

    private void RefreshList()
    {
        var loc = LocalizationService.Instance;
        string q = SearchBox.Text.Trim();

        if (!string.IsNullOrEmpty(q))
        {
            MoreSection.Visibility = Visibility.Collapsed;
            MainSectionTitle.Text = loc["Emoji.SearchResults"];
            EmojiItems.ItemsSource = Catalog
                .Where(i =>
                    i.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    i.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    i.Glyph.Contains(q, StringComparison.Ordinal))
                .GroupBy(i => i.Glyph)
                .Select(g => WithSkinTone(g.First()))
                .ToList();
        }
        else if (_activeCategory == "Recent")
        {
            MainSectionTitle.Text = loc["Emoji.CatRecent"];
            var recents = new List<EmojiItem>();
            var recentGlyphs = _engine?.Settings.RecentEmojis;
            if (recentGlyphs is { Count: > 0 })
            {
                foreach (var g in recentGlyphs.Take(24))
                {
                    string stripped = StripSkinTone(g);
                    var match = Catalog.FirstOrDefault(c => StripSkinTone(c.Glyph) == stripped || c.Glyph == g);
                    if (match is not null)
                        recents.Add(match with { Glyph = match.SupportsSkinTone ? ApplySkinTone(match.Glyph, true) : g });
                    else
                        recents.Add(new EmojiItem(g, "Recent", g, g));
                }
            }
            else
            {
                recents.AddRange(Catalog.Take(18).Select(WithSkinTone));
            }
            EmojiItems.ItemsSource = recents;

            // Show all emojis below Recent so user can scroll freely just like Teams
            MoreSection.Visibility = Visibility.Visible;
            MoreSectionTitle.Text = loc["Emoji.AllPopular"];
            MoreItems.ItemsSource = Catalog
                .GroupBy(i => i.Glyph)
                .Select(g => WithSkinTone(g.First()))
                .ToList();
        }
        else
        {
            MoreSection.Visibility = Visibility.Collapsed;
            MainSectionTitle.Text = _activeCategory switch
            {
                "Smileys" => loc["Emoji.CatSmileys"],
                "Gestures" => loc["Emoji.CatGestures"],
                "People" => loc["Emoji.CatPeople"],
                "Animals" => loc["Emoji.CatAnimals"],
                "Food" => loc["Emoji.CatFood"],
                "Travel" => loc["Emoji.CatTravel"],
                "Objects" => loc["Emoji.CatObjects"],
                "Activities" => loc["Emoji.CatActivities"],
                "Symbols" => loc["Emoji.CatSymbols"],
                _ => _activeCategory
            };
            EmojiItems.ItemsSource = Catalog
                .Where(i => i.Category == _activeCategory)
                .Select(WithSkinTone)
                .ToList();
        }

        UpdateCategoryVisualState();
    }

    private void UpdateCategoryVisualState()
    {
        bool searching = !string.IsNullOrEmpty(SearchBox.Text.Trim());
        var accent = TryFindResource("AccentBrush") as WpfBrush ?? System.Windows.Media.Brushes.DodgerBlue;
        var soft = TryFindResource("BgHoverBrush") as WpfBrush ?? System.Windows.Media.Brushes.Transparent;
        var secondary = TryFindResource("TextSecondaryBrush") as WpfBrush ?? System.Windows.Media.Brushes.Gray;
        foreach (var btn in _categoryButtons)
        {
            bool active = !searching && (btn.Tag as string) == _activeCategory;
            btn.Background = active ? soft : System.Windows.Media.Brushes.Transparent;
            btn.Foreground = active ? accent : secondary;
        }
    }

    private void OnEmojiLeftClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not EmojiItem item) return;
        if (_isReactionMode)
        {
            EmitPicked(item.Glyph, submitImmediately: true);
            return;
        }
        bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool submit = AllowQuickSend && shiftHeld;
        EmitPicked(item.Glyph, submitImmediately: submit);
    }

    private void OnEmojiRightClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not EmojiItem item) return;
        e.Handled = true;
        if (_isReactionMode)
        {
            EmitPicked(item.Glyph, submitImmediately: true);
            return;
        }
        EmitPicked(item.Glyph, submitImmediately: AllowQuickSend);
    }

    private void EmitPicked(string glyph, bool submitImmediately)
    {
        RecordMru(glyph);
        bool stayOpen = !_isReactionMode && !submitImmediately && (_engine?.Settings.EmojiStayOpen ?? PinStayOpenBtn.IsChecked == true);
        EmojiPicked?.Invoke(new EmojiPickedEventArgs(glyph, submitImmediately, stayOpen));
    }

    private void RecordMru(string glyph)
    {
        if (_engine is null) return;
        var list = _engine.Settings.RecentEmojis;
        string stripped = StripSkinTone(glyph);
        list.RemoveAll(x => StripSkinTone(x) == stripped || x == glyph);
        list.Insert(0, glyph);
        if (list.Count > 24)
            list.RemoveRange(24, list.Count - 24);
        _engine.SaveSettings();
        if (_activeCategory == "Recent" && string.IsNullOrEmpty(SearchBox.Text))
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
