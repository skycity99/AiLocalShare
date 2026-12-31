# AiLocalShare

[繁體中文](#繁體中文) | [简体中文](#简体中文) | [English](#english) | [日本語](#日本語)

---

## 繁體中文

**AiLocalShare** 是一款基於 .NET 10 (WPF) 開發的區域網路（LAN）即時通訊、加密檔案傳輸、即時 P2P 視訊通話與互動協作白板桌面應用程式（純 Windows 原生 API，零第三方套件）。

### 主要功能

- **自動探索與混合傳輸引擎**：支援 UDP 區網廣播探索、雙向 TCP 直連（含 Reverse-TCP），並在 TCP 受阻時自動降級為內建的 **Reliable UDP** 傳輸。
- **端對端加密**：預設啟用 **ECDH P-256** 金鑰交換與 **AES-256-GCM** 加密傳輸（通訊／檔案與媒體串流獨立加密通道），保障共用 Wi-Fi / 區網安全。
- **純 Windows 原生 P2P 視訊與語音通話**：支援內建／外接鏡頭、H.264 / H.265 / VP8 / VP9 與 AAC / Opus / PCM 編解碼、Intel QSV / NVIDIA NVENC / AMD AMF 硬體加速、UDP/TCP 加密傳輸、切換分頁右下角 Mini PiP，並可切換傳送 **麥克風＋本機系統音效**（WASAPI Process-Isolated Loopback 即時混音）。
- **互動協作向量白板與跨螢幕吸管**：支援真幾何切割橡皮擦、360° 旋轉縮放、螢幕截圖貼入、可編輯文字方塊、PNG／`.ailswb` 專案存檔，以及可吸取任意視窗與外部 App 顏色的全域螢幕放大鏡吸管。
- **全彩 Emoji 系統**：以原生 Direct2D + DirectWrite (`ENABLE_COLOR_FONT`) 渲染全彩表情符號，涵蓋高密度 Emoji 選擇面板、聊天／廣播／白板文字輸入框、聊天氣泡與側邊欄預覽。
- **檔案與資料夾傳輸**：支援拖放檔案／資料夾（保留完整目錄結構）、斷點續傳（`.ailspart`）與 SHA-256 校驗、多裝置群發廣播。
- **霓虹對戰遊戲大廳（9 款遊戲・單人／4 階 AI／區網 1v1 & 2–4P）**：內建 **霓虹俄羅斯方塊、五子棋、魔法氣泡、寶石方塊、3D 霓虹貪食蛇（4 向／360°）、霓虹 2048、黑白棋（6/8/10/12）、台灣暗棋（4×8 零作弊宗師 AI）與霓虹打磚塊 · 雙人彈珠台（3 地圖／重擊／20 球大亂撞）**，具備加密區網低延遲差異同步、即時合成音效與獨立彈出視窗。
- **多語系、紀錄與個人化外觀**：SQLite (WAL + FTS5) 紀錄搜尋與網路診斷，支援 **繁體中文／简体中文／English／日本語** 與多款深淺佈景主題。

### 畫面預覽

#### 1. 精簡聊天室、全彩 Emoji 與加密連線
![Chat Room View](snap/2026-12-18_143321.png)

#### 2. 互動協作白板、截圖旋轉與彩色工具列
![Interactive Whiteboard View](snap/2026-12-18_143717.png)

#### 3. 即時 HD 視訊通話與本機音效混音（P2P 硬體加速）
![Live Video Call View](snap/2026-12-18_143852.png)

#### 4. 即時視訊與語音硬體加速設定（Media Foundation / WASAPI）
![Media Settings View](snap/2026-12-18_144022.png)

#### 5. 系統設定頁（身份路徑、加密、外觀語系與網路埠）
![Settings View](snap/2026-12-17_163937.png)

#### 6. 檔案傳輸總管（ModernLight 主題）
![File Transfer Manager View](snap/2026-12-17_163955.png)

#### 7. 霓虹遊戲大廳（9 款單人／4 階 AI／區網 1v1 & 2–4P 對戰遊戲）
![Neon Game Lobby View](snap/2026-12-31_165705.png)

### 建置與測試

```powershell
# 建置整個解決方案
dotnet build AiLocalShare.sln

# 執行單元與整合測試
dotnet run --project tests\AiLocalShare.Tests
```

---

## 简体中文

**AiLocalShare** 是一款基于 .NET 10 (WPF) 开发的局域网（LAN）即时通信、加密文件传输、实时 P2P 视频通话与交互协同白板桌面应用程序（纯 Windows 原生 API，零第三方组件）。

### 主要功能

- **自动发现与混合传输引擎**：支持 UDP 局域网广播发现、双向 TCP 直连（含 Reverse-TCP），并在 TCP 受阻时自动降级为内置的 **Reliable UDP** 传输。
- **端到端加密**：默认启用 **ECDH P-256** 密钥交换与 **AES-256-GCM** 加密传输，保障共用 Wi-Fi / 局域网下的消息、文件与音视频流安全。
- **纯 Windows 原生 P2P 视频与语音通话**：支持内置／外接摄像头、H.264 / H.265 / VP8 / VP9 与 AAC / Opus / PCM 编解码、GPU 硬件加速、UDP/TCP 加密传输、切换分页右下角 Mini PiP，并支持 **麦克风＋本机系统声音** 双源混音发送（WASAPI Process-Isolated Loopback）。
- **交互协同白板与跨屏幕吸管**：支持真几何切割橡皮擦、360° 旋转缩放、屏幕截图贴入、可编辑文本框、PNG／`.ailswb` 导出，以及可跨任意窗口与外部应用取色的全局放大镜吸管。
- **全彩 Emoji 系统**：使用原生 Direct2D + DirectWrite (`ENABLE_COLOR_FONT`) 渲染彩色表情，全面覆盖高密度选择面板、聊天／广播／白板输入框、聊天气泡与侧边栏预览。
- **霓虹对战游戏大厅（9 款游戏・单人／4 阶 AI／局域网 1v1 & 2–4P）**：内置 **霓虹俄罗斯方块、五子棋、魔法气泡、宝石方块、3D 霓虹贪吃蛇（4 向／360°）、霓虹 2048、黑白棋（6/8/10/12）、台湾暗棋（4×8 零作弊宗师 AI）与霓虹打砖块 · 双人弹珠台（3 地图／重击／20 球大乱撞）**，具备加密局域网低延迟差异同步、实时合成音效与独立弹出窗口。
- **文件传输与多语言主题**：支持拖放文件／文件夹与断点续传（`.ailspart` + SHA-256）、SQLite (WAL + FTS5) 记录检索、**繁體中文／简体中文／English／日本語** 与多款深浅主题。

### 界面预览

#### 1. 精简聊天室、全彩 Emoji 与加密连接
![Chat Room View](snap/2026-12-18_143321.png)

#### 2. 交互协同白板、截图旋转与彩色工具栏
![Interactive Whiteboard View](snap/2026-12-18_143717.png)

#### 3. 实时 HD 视频通话与本机声音混音（P2P 硬件加速）
![Live Video Call View](snap/2026-12-18_143852.png)

#### 4. 实时视频与语音硬件加速设置（Media Foundation / WASAPI）
![Media Settings View](snap/2026-12-18_144022.png)

#### 5. 系统设置页（身份路径、加密、外观语言与网络端口）
![Settings View](snap/2026-12-17_163937.png)

#### 6. 文件传输管理器（ModernLight 主题）
![File Transfer Manager View](snap/2026-12-17_163955.png)

#### 7. 霓虹游戏大厅（9 款单人／4 阶 AI／局域网 1v1 & 2–4P 对战游戏）
![Neon Game Lobby View](snap/2026-12-31_165705.png)

### 构建与测试

```powershell
# 构建整个解决方案
dotnet build AiLocalShare.sln

# 运行单元与集成测试
dotnet run --project tests\AiLocalShare.Tests
```

---

## English

**AiLocalShare** is a .NET 10 (WPF) desktop application for local area network (LAN) instant messaging, encrypted file sharing, live P2P video/audio calls, and interactive collaborative whiteboarding — built exclusively on native Windows APIs with zero third-party libraries.

### Key Features

- **Auto-Discovery & Hybrid Transport**: Supports UDP LAN discovery, bidirectional TCP direct connections (including Reverse-TCP), and automatic fallback to **Reliable UDP** when TCP is blocked.
- **End-to-End Encryption**: Enabled by default using **ECDH P-256** key exchange and **AES-256-GCM** encryption across messages, file transfers, whiteboard sync, and media streams.
- **Native Hardware-Accelerated P2P Video & Voice Calls**: Supports built-in/external webcams, H.264 / H.265 / VP8 / VP9 and AAC / Opus / PCM codecs, Intel QSV / NVIDIA NVENC / AMD AMF hardware acceleration, UDP/TCP media transport, draggable Mini PiP, and live **Mic + System Audio mixing** via Windows Process-Isolated WASAPI Loopback.
- **Interactive Vector Whiteboard & Global Eyedropper**: Features true geometric eraser cuts, 360° rotation/resize, screenshot capture paste, editable rich text with color emojis, `.ailswb`/PNG export, and a native Win32 full-screen magnifier eyedropper capable of sampling any window or external app across monitors.
- **Full-Color Native Emoji Engine**: Renders crisp Windows 11 color emojis via Direct2D/DirectWrite (`ENABLE_COLOR_FONT`) across the dense emoji picker, chat/broadcast/whiteboard inputs, chat bubbles, and sidebar previews.
- **Neon Game Arena (9 Games · Solo / 4-Tier AI / Encrypted 1v1 & 2–4P LAN)**: Includes **Neon Tetris, Gomoku, Puyo, Columns, 3D Snake (4-Way / 360°), 2048, Reversi (6/8/10/12), Taiwan Dark Chess (4×8 Zero-Peek Grandmaster AI), and Neon Pinball Breakout (3 maps, Perfect Smash, 20-ball chaos)** with ultra-compact LAN delta sync, procedural synth audio, and pop-out stage windows.
- **File Transfers, Local History & Themes**: Folder structure transfers with `.ailspart` resume + SHA-256 verification, SQLite (WAL + FTS5) search, diagnostics, 4 UI languages (**Traditional Chinese, Simplified Chinese, English, Japanese**), and customizable themes.

### Screenshots

#### 1. Compact Chat Room, Full-Color Emojis & Encrypted Session
![Chat Room View](snap/2026-12-18_143321.png)

#### 2. Collaborative Vector Whiteboard, Screenshot Transform & Color Toolbar
![Interactive Whiteboard View](snap/2026-12-18_143717.png)

#### 3. Live HD P2P Video Call with System Audio Mixing
![Live Video Call View](snap/2026-12-18_143852.png)

#### 4. Video & Audio Hardware Acceleration Settings (Media Foundation / WASAPI)
![Media Settings View](snap/2026-12-18_144022.png)

#### 5. System Settings (Identity, Encryption, Appearance & Network Ports)
![Settings View](snap/2026-12-17_163937.png)

#### 6. File Transfer Manager (ModernLight Theme)
![File Transfer Manager View](snap/2026-12-17_163955.png)

#### 7. Neon Game Arena (9 Games · Solo / 4-Tier AI / Encrypted 1v1 & 2–4P LAN)
![Neon Game Lobby View](snap/2026-12-31_165705.png)

### Build & Test

```powershell
# Build the solution
dotnet build AiLocalShare.sln

# Run unit & integration tests
dotnet run --project tests\AiLocalShare.Tests
```

---

## 日本語

**AiLocalShare** は、.NET 10 (WPF) と純粋な Windows ネイティブ API のみ（サードパーティ製ライブラリ不使用）で構築された LAN 向けインスタントメッセージ・暗号化ファイル転送・P2P ビデオ通話・インタラクティブホワイトボードアプリです。

### 主な機能

- **自動検出＆ハイブリッド転送**：UDP ブロードキャスト探索、双方向 TCP 直接接続（Reverse-TCP 対応）、TCP 遮断時の **Reliable UDP** 自動フォールバックを搭載。
- **エンドツーエンド暗号化**：**ECDH P-256** 鍵交換と **AES-256-GCM** 暗号化により、メッセージ・ファイル・ホワイトボード・メディア通信を保護。
- **Windows ネイティブ ハードウェア支援 P2P ビデオ＆音声通話**：内蔵／外付けカメラ、H.264 / H.265 / VP8 / VP9 / AAC / Opus / PCM コーデック、GPU ハードウェアエンコード／デコード、UDP/TCP 切替、Mini PiP、さらに **マイク＋PC システム音声** の同時ミキシング送信（WASAPI Process-Isolated Loopback）に対応。
- **共同編集ホワイトボード＆全画面スポイト**：幾何カット消しゴム、360° 回転・拡大縮小、スクリーンショット貼り付け、カラー絵文字対応テキスト、`.ailswb`／PNG 出力、他アプリを含む画面全体から色を取得できる拡大鏡スポイトを搭載。
- **フルカラー絵文字エンジン**：Direct2D + DirectWrite（`ENABLE_COLOR_FONT`）により、絵文字ピッカー・チャット／一斉送信／ホワイトボード入力欄・吹き出し・一覧プレビューまでネイティブカラー絵文字で表示。
- **ネオン対戦ゲームロビー（全 9 種・ソロ／4 段階 AI／暗号化 LAN 1v1 & 2–4P）**：**ネオンテトリス、五目並べ、ぷよバトル、コラムス、3D スネーク（4方向／360°）、2048、リバーシ（6/8/10/12）、台湾暗棋（4×8 非チート上級 AI）、ネオンピンボール崩し（3マップ・スマッシュ・20球乱戦）**を搭載。低遅延デルタ同期、プロシージャル合成効果音、別ウィンドウ表示に対応。
- **ファイル転送・ローカル履歴・多言語テーマ**：フォルダ構造転送・レジューム（`.ailspart` ＋ SHA-256 検証）、SQLite (WAL + FTS5) 検索、4言語（**繁体字中国語・簡体字中国語・英語・日本語**）と複数テーマに対応。

### スクリーンショット

#### 1. チャットルーム・フルカラー絵文字＆暗号化セッション
![Chat Room View](snap/2026-12-18_143321.png)

#### 2. 共同編集ホワイトボード＆カラーツールバー
![Interactive Whiteboard View](snap/2026-12-18_143717.png)

#### 3. リアルタイム HD ビデオ通話＆PC 音声ミキシング
![Live Video Call View](snap/2026-12-18_143852.png)

#### 4. ビデオ・音声ハードウェアアクセラレーション設定
![Media Settings View](snap/2026-12-18_144022.png)

#### 5. システム設定（識別情報、暗号化、外観・言語、ネットワークポート）
![Settings View](snap/2026-12-17_163937.png)

#### 6. ファイル転送マネージャー（ModernLight テーマ）
![File Transfer Manager View](snap/2026-12-17_163955.png)

#### 7. ネオンゲームロビー（全 9 種・ソロ／4 段階 AI／LAN 1v1 & 2–4P 対戦）
![Neon Game Lobby View](snap/2026-12-31_165705.png)

### ビルドとテスト

```powershell
# ソリューションをビルド
dotnet build AiLocalShare.sln

# 単体・統合テストを実行
dotnet run --project tests\AiLocalShare.Tests
```
