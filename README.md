# ComfyUI-Pie-Browser

Ultra-lightweight, zero-bloat, zero-VRAM standalone WebView2 browser built strictly for running your ComfyUI canvas on Windows.

> **Why?** Standard browsers (Chrome, Edge, Firefox) routinely reserve 300 MB–1+ GB of GPU VRAM for hardware compositing, tabs, and extensions — VRAM that directly competes with ComfyUI models. `ComfyUI-Pie-Browser` runs your ComfyUI UI in strict software-rendered WebView2 (~0 MB VRAM) with zero browser chrome or background services.

![ComfyUI Pie Browser waiting screen](docs/screenshot.png)

*Zero browser chrome — shows a minimal dark waiting screen when opened before ComfyUI and loads the canvas automatically once the server comes online.*

## Features
- **Zero GPU hardware acceleration (~0 MB VRAM):** Launches WebView2 in strict software-only rendering mode (`--disable-gpu`, `--disable-gpu-compositing`, `--disable-gpu-rasterization`, `--disable-accelerated-2d-canvas`, `--disable-webgl`, `--disable-webgl2`).
- **Zero browser bloat:** No URL bar, no tabs, no sidebar, no Copilot, no extensions, no sync, no autofill, no background services — just your ComfyUI canvas.
- **Auto-wait & auto-reconnect:** Open it before or after starting ComfyUI. Shows a clean dark waiting screen and loads ComfyUI automatically as soon as the server comes online.
- **Persists your ComfyUI settings:** Keeps all ComfyUI browser settings (`localStorage`, `IndexedDB`, cookies) in a dedicated profile (`%LocalAppData%\ComfyUI-Pie-Browser\profile` by default) and remembers your window size and position in `config.json`.
- **One-click Edge settings import:** Extracts **only** your ComfyUI `localStorage` and `IndexedDB` from Microsoft Edge — zero data from any other website.
- **Tiny footprint:** Reuses the Windows WebView2 Runtime already installed on your PC (< 1 MB total on disk).

## Requirements
- **Windows 10 / 11 (64-bit)**
- **Microsoft Edge WebView2 Runtime** (pre-installed on Windows 11 and most Windows 10 PCs; if missing, grab the [Evergreen Bootstrapper](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)).

## Installation & Usage
1. Download `ComfyUI-Pie-Browser-Portable.zip` from the [latest release](https://github.com/ImmortalPie/ComfyUI-Pie-Browser/releases/latest) and extract it anywhere.
2. Double-click `ComfyUIPieBrowser.exe`.
3. Start ComfyUI (before or after opening the browser) — the canvas loads automatically at `http://127.0.0.1:8188`.

*(Note: Because the binary is not code-signed, Windows SmartScreen may show a prompt on first launch — click **More info → Run anyway**, or build it locally from source in seconds using `.\build.ps1`.)*

### Transferring Your ComfyUI Settings from Edge
1. Close Microsoft Edge (recommended so Edge flushes the latest settings to disk).
2. Double-click **`Import-Edge-Settings.bat`** on the PC where you normally open ComfyUI in Edge.
3. It extracts **only** your ComfyUI `localStorage` keys (and ComfyUI `IndexedDB`, if present) from Edge and applies them automatically the next time Pie Browser loads ComfyUI.

**Manual fallback (works from any browser / PC):**
Open ComfyUI in your current browser, press `F12` → **Console**, and run:
```js
copy(JSON.stringify(localStorage))
```
Paste into a file named `import_settings.json` next to `ComfyUIPieBrowser.exe` and launch Pie Browser — it imports everything automatically and removes the temporary file.

### Keyboard Shortcuts
- `F5` — Reload ComfyUI (or retry connection while on the waiting screen)
- `Ctrl + Shift + R` — Hard navigate back to your configured ComfyUI URL

## Configuration (`config.json`)
`config.json` is created automatically on first launch (see [`config.example.json`](config.example.json)).

| Setting | Default | Description |
|---|---|---|
| `url` | `"http://127.0.0.1:8188"` | Default ComfyUI URL. You can also override per launch via CLI: `ComfyUIPieBrowser.exe http://127.0.0.1:8189`. |
| `profileDir` | `""` | Leave `""` to store browser profile data in `%LocalAppData%\ComfyUI-Pie-Browser\profile` (recommended, especially in cloud-synced folders). Set to `"./profile"` for portable storage next to the `.exe`. |
| `pollIntervalMs` | `1500` | How often to check if ComfyUI is online while on the waiting screen (ms). |
| `disableGpu` | `true` | Keeps GPU acceleration completely off (~0 MB VRAM). Set to `false` if you need WebGL / 3D preview nodes or GPU-accelerated panning on very large graphs. |
| `enableDevTools` | `false` | Set `true` only if you need F12 browser DevTools. |
| `diskCacheLimitMb` | `50` | Caps WebView2 disk cache size (MB). |

## Building from Source
Requires only Windows PowerShell and the built-in .NET Framework 4 `csc.exe` compiler (no Visual Studio or .NET SDK needed). If the WebView2 SDK DLLs aren't present locally, `build.ps1` fetches them automatically from NuGet.

```powershell
# Compile ComfyUIPieBrowser.exe
.\build.ps1

# Compile and package dist\ComfyUI-Pie-Browser-Portable.zip
.\build.ps1 -Package
```

## License
[MIT](LICENSE)

---

*Note: Built with AI assistance.*
