<p align="center">
  <img src="assets/icon.png" alt="MapleGlass Icon" width="96" height="96" />
</p>

<h1 align="center">MapleGlass</h1>

<p align="center">
  極簡深色風格的 Windows 懸浮半透明 <strong>Web 播放器 ＋ 電子書閱讀器 ＋ 技能倒數提醒</strong><br />
  專為邊玩楓之谷（或其他視窗化遊戲）邊追劇、看影片、看書設計
</p>

---

## 安裝與啟動

1. 前往 [**GitHub Releases**](https://github.com/ji3g4aunaun/maple-glass/releases) 下載最新版本的 `MapleGlass-Setup-*.exe`。
2. 雙擊安裝程式（免管理員權限、已內建 .NET 10 執行環境，Windows 10 / 11 64 位元皆可直接使用）。
3. 安裝完成後，直接從**桌面圖示**或**開始功能表 → MapleGlass** 啟動即可。

> 若未安裝 Microsoft Edge WebView2 Runtime（Windows 11 與新版 Windows 10 皆已內建），請至 [Microsoft 官方頁面](https://developer.microsoft.com/microsoft-edge/webview2/) 安裝 Evergreen Runtime。

---

## 使用時需要「系統管理員權限」嗎？

| 使用情境 | 需要系統管理員嗎？ | 說明 |
|---|---|---|
| 一般看影片、看書、搭配一般權限遊戲 | **不需要** | 直接雙擊桌面圖示啟動即可，所有功能與全域快捷鍵皆正常運作。 |
| 邊玩**楓之谷**（或其他以系統管理員啟動的遊戲），只用滑鼠點右上角微鈕操作 | **不需要** | 懸浮置頂、半透明、滑鼠穿透，以及鎖定時右上角的 **`解鎖` / `隱藏` 浮動微鈕** 都不需要管理員權限。 |
| 邊玩**楓之谷**，且希望在遊戲視窗內**直接按鍵盤快捷鍵**（如 `Ctrl+Alt+L` / `Ctrl+Shift+H`） | **需要** | 因楓之谷以系統管理員執行，Windows UIPI 安全機制會隔離一般權限程式的全域快捷鍵。只要右鍵右下角系統匣圖示點一次 **「以系統管理員身分重啟」**（或右鍵桌面捷徑 → 以系統管理員身分執行），即可在遊戲內直接按快捷鍵。 |

> **安全性與防作弊說明**：本工具僅使用標準 Windows 視窗置頂、透明度、穿透樣式與 `RegisterHotKey` API，**不讀取遊戲記憶體、不注入 DLL、不截圖辨識、不使用低階鍵盤 Hook、也不向遊戲送出任何按鍵**。使用時請將遊戲設為 **視窗化** 或 **無邊框視窗化** 模式。

---

## 主要特色

- **原生 WebView2 影音播放＋自訂書籤**：內建快速切換 **YouTube、巴哈姆特動畫瘋、Netflix（支援 PlayReady / Widevine DRM 與持久登入）**，網址列可直接貼網址、拖放本機影片或輸入關鍵字搜尋；右側 **`☆ / ★`** 可一鍵收藏任意喜歡的網站、右鍵自訂書籤名稱，點擊 **`書籤`** 快速開啟或移除。
- **小窗內全螢幕**：點擊 YouTube / 動畫瘋 / Netflix 的全螢幕按鈕時，自動隱藏工具列並鋪滿懸浮小窗，不會蓋滿整個螢幕。
- **真半透明＋滑鼠穿透鎖定**：透明度 `15%～100%` 自由調整（滑桿支援滾輪微調），鎖定後滑鼠直接穿過影片點到遊戲、不搶焦點；鎖定期間右上角會顯示不搶焦點的 **`解鎖` / `隱藏` 微鈕**，跳測謊機一鍵收起。
- **極簡深色電子書閱讀器**：
  - 點上方 **`書庫`** 可一鍵開啟線上書櫃（**博客來電子書櫃**、**誠品線上電子書櫃**），或開啟本機 **EPUB / PDF / TXT / Markdown**（亦可直接拖放書檔進視窗），自動記錄最近書單。
  - EPUB / TXT / MD 採用零磁碟解壓按需串流，支援章節目錄、`A- / A+` 字體縮放、**橫排／直排切換**（直排支援滑鼠滾輪橫向翻頁）、三種主題（暗黑／暖暗／紙白）與自動記憶閱讀進度。
  - 若不小心拖入 `.acsm`（Adobe 下載憑證）或 DRM 加密 EPUB 會跳出明確中文引導。
- **補技能循環倒數提醒**：
  - 底部膠囊型技能計時列（純畫面模式也看得到），支援自訂技能名稱、秒數、是否循環與獨立提示音音量（`0%～100%` 附試聽）。
  - 剩 5 秒外框轉琥珀預警，到期外框紅橘閃爍 5 秒＋柔和提示音。

---

## 全域快捷鍵（支援完全自訂＋即時衝突偵測）

- 點擊上方工具列 **`⌨`**（或系統匣右鍵 → **自訂快捷鍵設定...**）可自由改綁全部 6 組快捷鍵，或將不用的項目設為**停用**。
- 按下新組合鍵的當下會直接向 Windows 測試註冊，若已被電腦上其他軟體佔用會**立即提示衝突**，不必盲猜重試。
- 若日後有其他軟體搶走預設按鍵，啟動時仍會**自動切換至備援快捷鍵**並即時顯示於提示與選單中。

| 功能 | 預設快捷鍵 | 自動備援 |
|---|---|---|
| 切換 **滑鼠穿透鎖定** | `Ctrl + Alt + L` | `Ctrl + Shift + F9` → `Alt + F9` |
| **一鍵隱藏／顯示**（跳測謊機急藏） | `Ctrl + Shift + H` | `Ctrl + Alt + H` → `Ctrl + Shift + F10` |
| 切換 **純畫面模式**（隱藏上方工具列） | `Ctrl + Shift + M` | `Ctrl + Alt + M` → `Ctrl + Shift + F11` |
| 降低／提高透明度（每次 10%） | `Ctrl + Shift + [` / `]` | `Ctrl + Alt + [` / `]` |
| 全部技能計時 **開始／暫停** | `Ctrl + Shift + T` | `Ctrl + Alt + T` → `Ctrl + Shift + F12` |

> 若找不到視窗或忘記解鎖，**雙擊右下角系統匣圖示**即可立刻顯示並解鎖，右鍵選單亦提供「重設視窗位置與透明度」。

---

## 從原始碼建置與打包安裝檔

需求：.NET 10 SDK（Windows）；若要打包 `.exe` 安裝檔另需 Inno Setup 6。

```powershell
# 編譯並執行自動化自檢
dotnet build -c Release
.\bin\Release\net10.0-windows\MapleGlass.exe --self-check

# 發佈獨立執行檔並打包 Windows 安裝程式 (dist\MapleGlass-Setup-1.3.1.exe)
dotnet publish -c Release -r win-x64 --self-contained true -o publish\win-x64
iscc installer\MapleGlass.iss
```

## License

本專案採用 [**GNU General Public License v3.0 (GPLv3)**](LICENSE) 開源授權：

- 自由使用、研究、修改與分享。
- 任何修改或重新打包散佈（含商業行為）皆須**維持 GPLv3 授權並完整公開原始碼**，不得閉源販售。
