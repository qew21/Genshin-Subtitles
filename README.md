# Genshin-Subtitles Documentation

[**DeepWiki**](https://deepwiki.com/qew21/Genshin-Subtitles)

[**English**](./README.md) | [**中文简体**](./README_CN.md)

## Overview

Genshin-Subtitles is an OCR-based application that provides real-time multi-language subtitles for games such as Genshin Impact and Honkai: Star Rail. It captures game text using optical character recognition technology, matches it against known text databases, and displays translated subtitles in a configurable overlay.

## Demo

The screenshot shows the application recognizing Chinese dialogue in Genshin Impact and displaying its English translation alongside the original text.

![Genshin-Subtitles displaying Chinese and English subtitles in Genshin Impact](images/demo.jpg)

### Core Functionality

Genshin-Subtitles enables players to:

1. Display dual-language subtitles during gameplay
2. Enjoy voice acting in one language while reading text in another
3. Select specific screen regions for text recognition
4. Configure subtitle appearance, position, and language preferences
5. Extract and process subtitles from video files

### System Requirements

- Windows 10/11 64-bit
- CPU with AVX instruction set support (required by PaddleOCR)
- .NET Framework 4.8 or higher
- At least 2GB available RAM
- Compatible games include Genshin Impact, Honkai: Star Rail, Honkai Impact 3rd, Zenless Zone Zero, Wuthering Waves, Arknights: Endfield, Silver Palace and Azur Promilia.

### Story text packs

- **Silver Palace** uses [SilverPalace_Data](https://github.com/alt3ri/SilverPalace_Data) scenario and chapter tables for Simplified Chinese, English, Japanese and Korean. Korean is available for output only. After upgrading from the Wiki source, download your selected languages again to include world events.
- **Azur Promilia** uses the CN and JP `story_text` tables from [AzurPromiliaData](https://github.com/X-Zero-L/AzurPromiliaData) for Simplified Chinese and Japanese.
- **Arknights: Endfield** uses the [cep-assets manifest](https://github.com/cmyyx/cep-assets/blob/main/manifest.json) to merge every chunk for the selected language.

Use the in-app downloader to convert the source tables. For manual installation, copy the converted `TextMap*.json` files to the matching game folder under `%APPDATA%\GI-Subtitles` (`SilverPalace`, `AzurPromilia` or `Endfield`).

## How It Works

```
┌─────────────────┐    ┌──────────────┐    ┌─────────────────┐
│ Game Screen     │ -> │ OCR Engine   │ -> │ Text Matcher    │
│ Capture         │    │ (PaddleOCR)  │    │ (Optimized)     │
└─────────────────┘    └──────────────┘    └─────────────────┘
                                                  │
                                                  v
┌─────────────────┐    ┌──────────────┐    ┌─────────────────┐
│ Subtitle        │ <- │ Translation  │ <- │ Language Pack   │
│ Overlay Display │    │ Lookup       │    │ Database        │
└─────────────────┘    └──────────────┘    └─────────────────┘
```

### Key Components

| Component | Description |
|-----------|-------------|
| **OCR Engine** | PaddleOCRSharp (PP-OCRv4 mobile) for text recognition |
| **OptimizedMatcher** | n-gram indexed fuzzy matching with Levenshtein distance |
| **VideoProcessor** | Extract subtitles from video files automatically |
| **Frame Detector** | Smart change detection to avoid redundant OCR |
| **Language Maps** | JSON files containing game text in 13+ languages |
| **Subtitle Overlay** | Customizable WPF overlay for displaying translations |

## Core Features

### 🚀 High-Performance Text Matcher (OptimizedMatcher)

- **n-gram Indexing**: 2-gram for Chinese, 4-gram for English - drastically reduces candidate set
- **FNV-1a Hashing**: Avoids creating millions of string objects, reduces memory footprint
- **Smart Line Parsing**: Automatically handles multi-line text, identifies headers and content
- **Fuzzy Matching**: Tolerates OCR recognition errors with Levenshtein distance

### 📹 Video Subtitle Extraction

- Automatically extract subtitles from video files
- Configurable recognition region (via `demo_region.json`)
- Batch process video content to generate bilingual subtitles

### 🎯 Frame Detection Optimization

- Intelligent screen change detection
- Triggers OCR only when text actually changes
- Significantly reduces CPU usage and power consumption

### 🔊 AI Voice Support

- Local AI voice file loading
- Online voice synthesis API support
- Automatically skips blank text

## Moving game data to another drive

Open **Settings → Language Pack Manager** to see the selected game's size, the total across games and the free space on C. Expand **Storage by game** for the storage path and individual sizes. Select **Refresh** after manually adding files.

Select **Move game data** and choose a writable folder on a local fixed NTFS drive. For example, selecting `D:\Subtitles` uses `D:\Subtitles\GI-Subtitles`. This subfolder must be empty. Confirm the location and available space, then restart from the dialog. No administrator privileges or Developer Mode are required.

Language packs, indexes and local voices move together. Directory junctions keep existing manual installation paths working. Games added to `Games.json` use the same location on the next launch. Settings, favorites, logs and the migration record stay in AppData. Use the same dialog to move again or restore the default location.

Leave the files untouched until migration finishes. Restart after an interruption to resume. If the drive letter changes, select the original `GI-Subtitles` directory when prompted. Keep the `.gi-storage-`, `.old-` and `.copy-` folders intact. The app preserves and verifies each file's Windows download origin marker (`Zone.Identifier`). Manual links, read-only or encrypted items and other NTFS data streams block migration. Back up and inspect the indicated files before retrying.

## Hotkeys

| Hotkey | Function |
|--------|----------|
| `Ctrl+Shift+S` | Start/Pause OCR recognition |
| `Ctrl+Shift+R` | Select recognition region |
| `Ctrl+Shift+H` | Hide/Show subtitles |

## Development

### Building

```powershell
# Restore packages.config, OCR models, and build with Visual Studio MSBuild.
# Do not use `dotnet build`: this solution is packages.config + .NET Framework.
pwsh -File scripts/Build.ps1 -Configuration Release
```

### Running Tests

```bash
# Run unit tests
dotnet vstest GI-Test\bin\Release\GI-Test.dll
```

### CI/CD

This project uses GitHub Actions for continuous integration:

- Automatic unit tests on every Push/PR
- OCR models downloaded from Release (not committed to Git)
- Test coverage: 8 test cases (7 passing, 1 conditionally skipped)

## Architecture Details

### OptimizedMatcher Algorithm

The matcher uses a two-stage approach:

1. **Indexing Phase** (build time):
   - Normalize all keys (lowercase, remove punctuation)
   - Build n-gram hash index (2-gram for CN, 4-gram for EN)
   - Use FNV-1a hash for fast lookup without string allocation

2. **Matching Phase** (runtime):
   - Extract n-grams from OCR input
   - Look up candidate entries via hash index
   - Score candidates with Levenshtein distance
   - Return best match above threshold

### Video Processing Pipeline

1. Load video file and region configuration
2. Extract frames at configurable interval
3. Run OCR on each frame
4. Match recognized text against language pack
5. Export subtitles with timestamps

## Language Support

Genshin-Subtitles supports translation between 13+ languages including:

- Chinese (Simplified & Traditional)
- English
- Japanese
- Korean
- French, German, Spanish, Russian, and more

Translation is accomplished by matching recognized text against a comprehensive database of game dialogues.

## Troubleshooting

### Common Issues

**OCR not recognizing text:**
- Ensure recognition region is correctly selected (`Ctrl+Shift+R`)
- Check that game is running in windowed or borderless mode
- Verify OCR models are downloaded (check `inference/` folder)

**High CPU usage:**
- Frame detection should minimize redundant processing
- Reduce recognition region size
- Ensure you're using the latest version with OptimizedMatcher

**Subtitles not matching:**
- Some text may have slight OCR errors - the fuzzy matcher handles most cases
- Check that language packs are up to date (right-click tray icon)

## License

This project is for educational and research purposes only.

## Acknowledgments

- [PaddleOCRSharp](https://github.com/raoyutian/PaddleOCRSharp) - OCR engine
- [Genshin_Datasets](https://github.com/AI-Hobbyist/Genshin_Voice_Sorting_Scripts) - Game text data
- [Dimbreath/animegamedata2](https://gitlab.com/Dimbreath/animegamedata2) - TextMap language packs
