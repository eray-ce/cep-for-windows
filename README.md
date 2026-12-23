<p align="center">
  <img src="Assets/cep-logo.svg" width="118" height="118" alt="CEp for Windows Logo" />
</p>

<h1 align="center">CEp for Windows</h1>

<p align="center">
  <strong>Hafif, %100 yerel, WPF (.NET 8) native Windows pano yöneticisi — Köşeden açılan Dock barı, büyüyen 2 sütunlu Pinler, Quicklinks ve Snippets.</strong><br/>
  <em>Lightweight, 100% local, native WPF (.NET 8) clipboard manager for Windows — Hot-corner Dock bar, expanding 2-column Pins, Quicklinks &amp; Snippets.</em>
</p>

<p align="center">
  <a href="#türkçe">🇹🇷 Türkçe</a> • <a href="#english">🇬🇧 English</a> • <a href="https://github.com/eray-ce/cep-for-mac">🍎 CEp for Mac</a>
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-3B82F6?style=flat-square" />
  <img alt="Stack" src="https://img.shields.io/badge/C%23-Native%20WPF%20(.NET%208)-1E3A5F?style=flat-square" />
  <img alt="Privacy" src="https://img.shields.io/badge/Privacy-100%25%20Local%20SQLite-10B981?style=flat-square" />
  <img alt="License" src="https://img.shields.io/badge/License-MIT-64748B?style=flat-square" />
</p>

---

<a id="türkçe"></a>
## 🇹🇷 Türkçe

### Köşeden Açılan Hızlı Dock Barı + Büyüyen Pinler Kutusu

**CEp for Windows**'un en öne çıkan özelliği: **Fareyi seçtiğin ekran köşesine (varsayılan: Sol Alt) götürdüğünde**, karanlık mavi buzlu cam bir yatay pano barı anında açılır; hemen yanındaki ayrı **Pinler** kutusu üzerine geldiğinde **2 sütun halinde büyüyerek** geniş alanda seçim yapmanı sağlar.

* **4 Köşe Desteği (Ayarlar → ⚙):** Görev çubuğunu altta, üstte veya yanda kullanman fark etmez — **Sol Alt**, **Sağ Alt**, **Sol Üst** veya **Sağ Üst** köşeden birini seçebilir (veya kapatabilirsin). Üst köşeler üst kenardan, alt köşeler alt kenardan açılır.
* **Fare Çekilince Otomatik Gizlenme:** İşin bitip fareyi çektiğinde bar kendiliğinden kaybolur.
* **Sürüklerken Tıklama-Geçirgen Gizlenme:** Herhangi bir görseli (PNG) veya yazıyı sürüklemeye başladığın anda bar görünmez olur; altındaki sohbet kutusuna, tarayıcıya, Photoshop'a veya klasöre rahatça bırakabilirsin.

<p align="center">
  <img src="Assets/screenshot-dock.jpg" alt="CEp for Windows — Köşeden Açılan Dock Barı ve Büyüyen Pinler Kutusu" width="100%" />
</p>

### 3 Sütunlu Tam Pencere (`Ctrl+I` — Değiştirilebilir)

Klasik pano yöneticilerinde pinlenen öğeler listenin en üstünde birikip son kopyalananları aşağı iter. **CEp for Windows**, pinler, görseller ve yazıları birbirinden net şekilde ayırır:

* **1. Sütun — Pinler (2 sütunlu ızgara):** Sabit metinler, görseller ve Quicklink'ler (`Ctrl+1`–`Ctrl+9` veya özel global kısayollarla).
* **2. Sütun — Son Kopyalananlar:** Üstte kutucuk ızgara halinde **Görseller** (`Win+Shift+S` ekran görüntüleri dahil), altta temiz **Yazılar**.
* **3. Sütun — Geniş Canlı Önizleme:** Büyük görsel/metin önizlemesi, kaynak uygulama, piksel/karakter ve tarih bilgisi.

<p align="center">
  <img src="Assets/screenshot-main.jpg" alt="CEp for Windows — 3 Sütunlu Ana Pencere" width="100%" />
</p>

### Öne Çıkan Özellikler

* **Odak Çalmayan Tasarım & Direkt Yapıştırma:** Dock barı açıldığında arkadaki uygulaman odak kaybetmez; çift tıkla veya `Enter` ile doğrudan imlecin olduğu yere yapıştırır (`Ctrl+V`).
* **Değiştirilebilir Ana Kısayol:** Varsayılan `Ctrl+I` kısayolunu **Ayarlar (`⚙`)** menüsünden istediğin tuş kombinasyonuyla (ör. `Alt+V`, `Ctrl+Shift+V`) değiştirebilirsin.
* **Pinlere Özel Global Kısayollar:** İstediğin pine özel başlık ve global kısayol (ör. `Alt+Shift+1`) ata; uygulama kapalıyken bile bastığın anda yapıştırsın veya Quicklink'i açsın.
* **Quicklinks & Snippets (`;kısaltma`):** Web adresleri ve yerel Windows klasörleri için tek tık Quicklink ekle; `;mail`, `;iban` gibi kısaltmalarla herhangi bir uygulamada otomatik metin genişlet (`{tarih}` ve `{saat}` destekli, Türkçe Q/F klavye uyumlu).
* **%100 Yerel & Hafif:** Electron yok, bulut yok, telemetri yok. Saf C# / WPF (.NET 8) + yerel SQLite (`%LOCALAPPDATA%\CEp\`). 300 pinlenmemiş öğe limiti (pinler asla silinmez), şifre yöneticisi koruması ve tek tık Windows başlangıç ayarı.

### Kısayollar

| Kısayol / Hareket | İşlev |
| :--- | :--- |
| **`Ctrl+I`** *(Ayarlardan değiştirilebilir)* | 3 sütunlu ana pencereyi aç / kapat |
| **Fare → Seçili Köşe** *(Sol Alt / Sağ Alt / Sol Üst / Sağ Üst)* | İnce Dock barı + büyüyen 2 sütunlu Pinler kutusunu aç |
| **Çift Tık / `Enter`** | İmlecin olduğu yere doğrudan yapıştır *(Quicklink ise aç)* |
| **Sürükle-Bırak** | Barı otomatik gizleyerek görseli (PNG) veya yazıyı başka uygulamaya bırak |
| **`Ctrl+C`** | Yalnızca panoya kopyala |
| **`Ctrl+1` – `Ctrl+9`** | Panel açıkken ilk 9 pini anında çalıştır |
| **Özel Global Kısayol** | Panel kapalıyken bile ilgili pini yapıştır / Quicklink'i aç |
| **`Tab` / `↑` `↓` / `Esc`** | Sütun ve öğeler arasında klavye gezintisi / Kapat |

### Kurulum

#### Seçenek 1: Hazır Uygulamayı İndir (Önerilen)
**[Releases](../../releases)** sayfasından ihtiyacına uygun paketi indirip ZIP'i aç ve `CEp.exe` dosyasına çift tıkla:

* **`CEp-for-Windows-v1.0.0-standalone.zip` (~65 MB — Önerilen):** Bilgisayarında .NET kurulu olmasa bile kurulumsuz, tek tıkla doğrudan çalışır.
* **`CEp-for-Windows-v1.0.0-lite.zip` (~3 MB — Hafif):** Sisteminde [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) zaten kuruluysa aynı uygulamanın çok daha küçük paketi.

> **İlk Açılış Notu (Windows SmartScreen):** Uygulama bireysel açık kaynak sertifikasız derlendiği için ilk açılışta *"Windows kişisel bilgisayarınızı korudu"* uyarısı çıkabilir; **Ek bilgi → Yine de çalıştır** diyerek başlatabilirsin. Uygulama sistem tepsisinde (sağ alt saat yanında) çalışır.

#### Seçenek 2: Kaynak Koddan Derle
[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) kurulu herhangi bir Windows 10/11 bilgisayarda:

```powershell
git clone https://github.com/eray-ce/cep-for-windows.git
cd cep-for-windows
dotnet publish CEpWindows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
.\publish\CEp.exe
```

---

<a id="english"></a>
## 🇬🇧 English

### Hot-Corner Quick Dock Bar + Expanding Pins Box

The signature feature of **CEp for Windows**: glide your cursor into your chosen screen corner (default: **Bottom-Left**) and a sleek, dark frosted-glass horizontal clipboard bar slides out immediately. Hover over the companion **Pins** box next to it and it smoothly expands into a spacious **2-column grid** for effortless picking.

* **4-Corner Configuration (Settings → ⚙):** Choose **Bottom-Left**, **Bottom-Right**, **Top-Left**, or **Top-Right** (or turn it off). Top corners open along the top edge; bottom corners open along the bottom edge above the taskbar.
* **Auto-Hide on Mouse Leave:** Move your cursor away and the bar disappears automatically.
* **Click-Through Auto-Hide While Dragging:** The moment you start dragging any image (PNG) or text card, the bar turns invisible and click-through so you can drop straight onto chats, browsers, or creative apps underneath.

<p align="center">
  <img src="Assets/screenshot-dock.jpg" alt="CEp for Windows — Hot-Corner Quick Dock Bar and Expanding Pins Box" width="100%" />
</p>

### 3-Column Floating Main Window (`Ctrl+I` — Customizable)

In traditional clipboard managers, pinned items stack at the top and bury recent copies. **CEp for Windows** keeps Pins, Images, and Text cleanly separated:

* **Column 1 — Pins (2-column grid):** Permanent text snippets, pinned images, and Quicklinks with `Ctrl+1`–`Ctrl+9` or custom global shortcuts.
* **Column 2 — Recent History:** Compact 3-column thumbnail grid for **Images & Screenshots** (`Win+Shift+S`) on top, clean scrollable **Text & Links** below.
* **Column 3 — Wide Live Preview:** Crisp full-size preview with source app, pixel/character stats, byte size, timestamp, and quick actions.

<p align="center">
  <img src="Assets/screenshot-main.jpg" alt="CEp for Windows — 3-Column Floating Main Window" width="100%" />
</p>

### Key Features

* **Non-Activating Dock & Direct Paste:** Opening the Dock bar never steals focus — double-click or press `Enter` to paste straight into your blinking cursor.
* **Customizable Main Shortcut:** Change the default `Ctrl+I` shortcut anytime in **Settings (`⚙`)** to any combo you prefer (e.g., `Alt+V`, `Ctrl+Shift+V`).
* **Per-Pin Global Shortcuts:** Assign custom titles and global hotkeys (e.g., `Alt+Shift+1`) to any pin to paste text/images or launch Quicklinks even while CEp is closed.
* **Quicklinks & Snippets (`;keyword`):** Add 1-click URL or local Windows folder Quicklinks, and expand text abbreviations like `;mail` or `;iban` in any app (supports `{tarih}` and `{saat}` placeholders).
* **100% Local & Native:** Pure C# / WPF (.NET 8) + local SQLite (`%LOCALAPPDATA%\CEp\`). No Electron, no cloud, no telemetry. 300-item auto-pruning limit for unpinned history (pins are never deleted), plus automatic password manager exclusion (`1Password`, `Bitwarden`, `KeePass`, `ExcludeClipboardContentFromMonitorProcessing`).

### Installation

#### Option 1: Download Prebuilt Binary (Recommended)
Download your preferred package from **[Releases](../../releases)**, unzip it, and run `CEp.exe`:

* **`CEp-for-Windows-v1.0.0-standalone.zip` (~65 MB — Recommended):** Self-contained single executable — works out of the box with no .NET installation required.
* **`CEp-for-Windows-v1.0.0-lite.zip` (~3 MB — Lightweight):** Tiny framework-dependent build if [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) is already installed.

#### Option 2: Build from Source
With [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10/11:

```powershell
git clone https://github.com/eray-ce/cep-for-windows.git
cd cep-for-windows
dotnet publish CEpWindows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
.\publish\CEp.exe
```

---

## Privacy & License

* All clipboard history, screenshots, pins, and snippets stay strictly local in `%LOCALAPPDATA%\CEp\`.
* Zero network calls, zero analytics, automatic password-manager exclusion.
* Looking for macOS? Check out **[CEp for Mac](https://github.com/eray-ce/cep-for-mac)**.
* Released under the [MIT License](LICENSE).
