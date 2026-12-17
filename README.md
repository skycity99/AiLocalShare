# AiLocalShare

[繁體中文](#繁體中文) | [简体中文](#简体中文) | [English](#english) | [日本語](#日本語)

---

## 繁體中文

**AiLocalShare** 是一款基於 .NET 10 (WPF) 開發的區域網路（LAN）即時通訊與加密檔案傳輸桌面應用程式，支援免伺服器自動探索、多裝置獨立聊天室、資料夾結構傳輸與跨防火牆備援連線。

### 主要功能

- **自動探索與混合傳輸引擎**：支援 UDP 區網廣播探索、雙向 TCP 直連（含 Reverse-TCP），並在 TCP 受阻時自動降級為內建的 **Reliable UDP** 傳輸。
- **端對端加密**：預設啟用 **ECDH P-256** 金鑰交換與 **AES-256-GCM** 加密傳輸，保障共用 Wi-Fi / 區網下的訊息與檔案安全。
- **多裝置獨立聊天室與分頁**：可同時與多台裝置開啟獨立聊天分頁或彈出獨立視窗（`⧉`），支援獨立草稿、圖片縮圖預覽、貼上截圖與全文搜尋。
- **檔案與資料夾傳輸**：支援拖放檔案／資料夾（保留完整目錄結構）、斷點續傳（`.ailspart`）與 SHA-256 校驗，以及多裝置群發廣播。
- **本機紀錄與診斷**：使用 SQLite (WAL + FTS5) 保存聊天與傳輸紀錄，內建網路與防火牆即時診斷頁面。
- **多語系與個人化外觀**：支援 **繁體中文／简体中文／English／日本語**（預設依 PC 系統語系自動切換，設定頁可即時變更），提供 4 種佈景主題與多款強調色。

### 畫面預覽

#### 1. 聊天室與加密連線（WarmSlate 主題）
![Chat Room View](snap/2026-12-17_163850.png)

#### 2. 系統設定頁（身份路徑、加密、外觀語系與網路埠）
![Settings View](snap/2026-12-17_163937.png)

#### 3. 檔案傳輸總管（ModernLight 主題）
![File Transfer Manager View](snap/2026-12-17_163955.png)

### 建置與測試

```powershell
# 建置整個解決方案
dotnet build AiLocalShare.sln

# 執行單元與整合測試
dotnet run --project tests\AiLocalShare.Tests
```

---

## 简体中文

**AiLocalShare** 是一款基于 .NET 10 (WPF) 开发的局域网（LAN）即时通信与加密文件传输桌面应用程序，支持免服务器自动发现、多设备独立聊天室、文件夹结构传输与跨防火墙备用连接。

### 主要功能

- **自动发现与混合传输引擎**：支持 UDP 局域网广播发现、双向 TCP 直连（含 Reverse-TCP），并在 TCP 受阻时自动降级为内置的 **Reliable UDP** 传输。
- **端到端加密**：默认启用 **ECDH P-256** 密钥交换与 **AES-256-GCM** 加密传输，保障共用 Wi-Fi / 局域网下的消息与文件安全。
- **多设备独立聊天室与标签页**：可同时与多台设备开启独立聊天标签页或弹出独立窗口（`⧉`），支持独立草稿、图片缩略图预览、粘贴截图与全文搜索。
- **文件与文件夹传输**：支持拖放文件／文件夹（保留完整目录结构）、断点续传（`.ailspart`）与 SHA-256 校验，以及多设备群发广播。
- **本地记录与诊断**：使用 SQLite (WAL + FTS5) 保存聊天与传输记录，内置网络与防火墙实时诊断页面。
- **多语言与个性化外观**：支持 **繁體中文／简体中文／English／日本語**（默认按 PC 系统语言自动切换，设置页可实时变更），提供 4 种主题与多款强调色。

### 界面预览

#### 1. 聊天室与加密连接（WarmSlate 主题）
![Chat Room View](snap/2026-12-17_163850.png)

#### 2. 系统设置页（身份路径、加密、外观语言与网络端口）
![Settings View](snap/2026-12-17_163937.png)

#### 3. 文件传输管理器（ModernLight 主题）
![File Transfer Manager View](snap/2026-12-17_163955.png)

### 构建与测试

```powershell
# 构建整个解决方案
dotnet build AiLocalShare.sln

# 运行单元与集成测试
dotnet run --project tests\AiLocalShare.Tests
```

---

## English

**AiLocalShare** is a .NET 10 (WPF) desktop application for local area network (LAN) instant messaging and encrypted file sharing. It requires no central server and supports automatic peer discovery, isolated multi-room chats, folder-structure transfers, and firewall-resilient transport.

### Key Features

- **Auto-Discovery & Hybrid Transport**: Supports UDP LAN broadcast discovery, bidirectional TCP direct connections (including Reverse-TCP), and automatic fallback to **Reliable UDP** when TCP is blocked.
- **End-to-End Encryption**: Enabled by default using **ECDH P-256** key exchange and **AES-256-GCM** encryption to protect messages and files over shared Wi-Fi / LAN networks.
- **Multi-Room Chat Tabs & Pop-Out Windows**: Chat with multiple peers simultaneously in isolated tabs or popped-out windows (`⧉`), with per-room drafts, inline image thumbnails, screenshot paste, and message search.
- **File & Folder Transfers**: Drag-and-drop files or folders (preserving directory structure), partial transfer resume (`.ailspart`) with SHA-256 verification, and multi-device broadcast.
- **Local History & Diagnostics**: Persists chat and transfer history in SQLite (WAL + FTS5) and includes a live network/firewall diagnostics tab.
- **Multi-Language & Themes**: Supports **Traditional Chinese, Simplified Chinese, English, and Japanese** (defaults dynamically to the PC's UI language and can be switched live in Settings), with 4 built-in themes and customizable accent colors.

### Screenshots

#### 1. Chat Room & Encrypted Session (WarmSlate Theme)
![Chat Room View](snap/2026-12-17_163850.png)

#### 2. System Settings (Identity, Encryption, Appearance & Network Ports)
![Settings View](snap/2026-12-17_163937.png)

#### 3. File Transfer Manager (ModernLight Theme)
![File Transfer Manager View](snap/2026-12-17_163955.png)

### Build & Test

```powershell
# Build the solution
dotnet build AiLocalShare.sln

# Run unit & integration tests
dotnet run --project tests\AiLocalShare.Tests
```

---

## 日本語

**AiLocalShare** は、.NET 10 (WPF) で構築されたローカルエリアネットワーク（LAN）向けのインスタントメッセージ＆暗号化ファイル転送デスクトップアプリです。サーバー不要の自動検出、複数デバイスとの独立チャット、フォルダ構造を保持した転送、ファイアウォール環境向けのフォールバック通信に対応しています。

### 主な機能

- **自動検出＆ハイブリッド転送**：UDP ブロードキャスト探索、双方向 TCP 直接接続（Reverse-TCP 対応）、TCP 遮断時の **Reliable UDP** 自動フォールバックを搭載。
- **エンドツーエンド暗号化**：**ECDH P-256** 鍵交換と **AES-256-GCM** 暗号化を既定で有効化し、共有 Wi-Fi / LAN 環境でも安全に通信・転送できます。
- **マルチチャットタブ＆別ウィンドウ表示**：複数の相手と同時に独立したチャットタブまたは別ウィンドウ（`⧉`）を開き、個別の下書き、画像プレビュー、スクリーンショット貼り付け、会話検索が可能です。
- **ファイル＆フォルダ転送**：ドラッグ＆ドロップによるファイル／フォルダ転送（ディレクトリ構造を保持）、レジューム機能（`.ailspart`）＋ SHA-256 検証、複数デバイスへの一斉送信に対応。
- **ローカル履歴＆ネットワーク診断**：SQLite（WAL + FTS5）でチャット・転送履歴を保存し、リアルタイムのネットワーク／ファイアウォール診断画面を備えています。
- **多言語＆テーマ対応**：**繁体字中国語・簡体字中国語・英語・日本語**に対応（既定では PC のシステム言語を自動検出し、設定画面から即座に切替可能）。4種類のテーマとアクセントカラーを選択できます。

### スクリーンショット

#### 1. チャットルーム＆暗号化セッション（WarmSlate テーマ）
![Chat Room View](snap/2026-12-17_163850.png)

#### 2. システム設定（識別情報、暗号化、外観・言語、ネットワークポート）
![Settings View](snap/2026-12-17_163937.png)

#### 3. ファイル転送マネージャー（ModernLight テーマ）
![File Transfer Manager View](snap/2026-12-17_163955.png)

### ビルドとテスト

```powershell
# ソリューションをビルド
dotnet build AiLocalShare.sln

# 単体・統合テストを実行
dotnet run --project tests\AiLocalShare.Tests
```
