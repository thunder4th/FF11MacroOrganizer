using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FF11MacroOrganizer.Core;

public enum DictionaryLanguage
{
    Japanese,
    English
}

public sealed record AutoTranslateEntry(
    uint Code,
    string Text,
    string Reading,
    string Category,
    bool IsItem,
    string NormalizedText,
    string NormalizedReading);

public sealed class AutoTranslateDictionary
{
    private const int ItemRecordSize = 0x1400; // 5,120 bytes

    private sealed record LanguageDatSet(
        byte LangByte,
        string MainAutoTranslateDat,
        string AreaDMsgDat,
        string JobDMsgDat,
        string AbilityDMsgDat,
        string SpellDMsgDat,
        (string RelPath, string Category)[] ItemDats);

    private static readonly LanguageDatSet JapaneseDatSet = new(
        LangByte: 0x01,
        MainAutoTranslateDat: @"ROM\168\24.DAT",
        AreaDMsgDat: @"ROM\165\63.DAT",
        JobDMsgDat: @"ROM\165\64.DAT",
        AbilityDMsgDat: @"ROM\181\68.DAT",
        SpellDMsgDat: @"ROM\181\69.DAT",
        ItemDats:
        [
            (@"ROM\0\4.DAT",     "アイテム(一般・素材)"),
            (@"ROM\0\5.DAT",     "アイテム(消費・薬品)"),
            (@"ROM\0\6.DAT",     "アイテム(武器)"),
            (@"ROM\0\7.DAT",     "アイテム(防具)"),
            (@"ROM\0\8.DAT",     "アイテム(アタッチメント)"),
            (@"ROM\0\9.DAT",     "アイテム(ギル)"),
            (@"ROM\286\72.DAT",  "アイテム(防具・IL装備)"),
            (@"ROM\301\114.DAT", "アイテム(追加一般)"),
            (@"ROM\217\20.DAT",  "アイテム(メイズタビュラ)"),
            (@"ROM\387\13.DAT",  "アイテム(セレスタイト等)"),
        ]);

    private static readonly LanguageDatSet EnglishDatSet = new(
        LangByte: 0x02,
        MainAutoTranslateDat: @"ROM\168\25.DAT",
        AreaDMsgDat: @"ROM\165\84.DAT",
        JobDMsgDat: @"ROM\165\86.DAT",
        AbilityDMsgDat: @"ROM\181\72.DAT",
        SpellDMsgDat: @"ROM\181\73.DAT",
        ItemDats:
        [
            (@"ROM\118\106.DAT", "Items (General)"),
            (@"ROM\118\107.DAT", "Items (Usable)"),
            (@"ROM\118\108.DAT", "Items (Weapons)"),
            (@"ROM\118\109.DAT", "Items (Armor)"),
            (@"ROM\118\110.DAT", "Items (Automaton)"),
            (@"ROM\174\48.DAT",  "Items (Currency)"),
            (@"ROM\286\73.DAT",  "Items (Armor / iLvl)"),
            (@"ROM\301\115.DAT", "Items (General 2)"),
            (@"ROM\217\21.DAT",  "Items (Maze Tabula)"),
            (@"ROM\387\14.DAT",  "Items (Misc)"),
        ]);

    private static readonly byte[] StringHeaderMarker = CreateStringHeaderMarker();

    private readonly Dictionary<uint, AutoTranslateEntry> _entries = new();
    private readonly Dictionary<string, List<uint>> _textToCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<uint>> _textToCodesIgnoreCase = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AutoTranslateEntry> _allEntries = [];
    private readonly List<string> _categories = [];

    // アイテムID -> (DATファイルパス, レコード先頭オフセット)
    private readonly Dictionary<ushort, (string FilePath, int Offset)> _itemLocations = new();
    // アイテムID -> デコード済み 32x32 BitmapSource キャッシュ
    private readonly Dictionary<ushort, BitmapSource?> _iconCache = new();

    public int Count => _entries.Count;
    public int StandardCount { get; private set; }
    public int ItemCount { get; private set; }
    public string? LoadedFf11Root { get; private set; }
    public DictionaryLanguage CurrentLanguage { get; private set; } = DictionaryLanguage.Japanese;
    public IReadOnlyList<string> Categories => _categories;

    private byte ActiveLangByte => CurrentLanguage == DictionaryLanguage.English ? (byte)0x02 : (byte)0x01;

    /// <summary>
    /// アイテムIDから現在の辞書言語のアイテム名を取得する
    /// </summary>
    public string? GetItemName(ushort itemId)
    {
        if (itemId == 0) return null;

        // 1. 現在の言語コードで引く (0x0701XXXX または 0x0702XXXX)
        uint code = 0x07000000u | ((uint)ActiveLangByte << 16) | itemId;
        if (TryResolve(code, out string text)) return text;

        // 2. 他言語のフォールバック
        uint jpCode = 0x07010000u | itemId;
        if (TryResolve(jpCode, out text)) return text;

        uint enCode = 0x07020000u | itemId;
        if (TryResolve(enCode, out text)) return text;

        return null;
    }

    /// <summary>
    /// アイテムIDから 32x32 アイコン画像をオンデマンド読み込み・キャッシュして返す
    /// </summary>
    public BitmapSource? GetItemIcon(ushort itemId)
    {
        if (itemId == 0) return null;

        if (_iconCache.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        if (!_itemLocations.TryGetValue(itemId, out var loc))
        {
            _iconCache[itemId] = null;
            return null;
        }

        var icon = LoadIconFromFile(loc.FilePath, loc.Offset);
        _iconCache[itemId] = icon;
        return icon;
    }

    private static BitmapSource? LoadIconFromFile(string filePath, int offset)
    {
        try
        {
            if (!File.Exists(filePath)) return null;

            byte[] raw = new byte[ItemRecordSize];
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (offset + ItemRecordSize > fs.Length) return null;
                fs.Seek(offset, SeekOrigin.Begin);
                fs.ReadExactly(raw);
            }

            byte[] dec = new byte[ItemRecordSize];
            DecodeRor5(raw, dec);

            return DecodeIcon(dec);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? DecodeIcon(ReadOnlySpan<byte> record)
    {
        // 1. 標準位置 (0x295: 0x280のヘッダ4B + フォーマット1B + テクスチャ名16B の直後) を優先チェック
        int headerBase = IsValidIconHeader(record, 0x295) ? 0x295 : FindIconHeaderOffset(record);
        if (headerBase < 0) return null;

        int biHeight = BinaryPrimitives.ReadInt32LittleEndian(record.Slice(headerBase + 8, 4));
        ushort biBitCount = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(headerBase + 14, 2));
        bool isBottomUp = biHeight > 0;

        byte[] bgra = new byte[32 * 32 * 4];
        bool hasVisiblePixel = false;

        if (biBitCount == 8)
        {
            int paletteBase = headerBase + 40;
            int pixelBase = paletteBase + 1024;
            if (pixelBase + 1024 > record.Length) return null;

            var paletteSlice = record.Slice(paletteBase, 1024);
            var pixelSlice = record.Slice(pixelBase, 1024);

            byte maxAlpha = 0;
            for (int i = 0; i < 256; i++)
            {
                byte a = paletteSlice[i * 4 + 3];
                if (a > maxAlpha) maxAlpha = a;
            }

            for (int y = 0; y < 32; y++)
            {
                int srcRow = (isBottomUp ? (31 - y) : y) * 32;
                int dstRow = y * 32 * 4;

                for (int x = 0; x < 32; x++)
                {
                    byte palIdx = pixelSlice[srcRow + x];
                    int palOffset = palIdx * 4;

                    byte b = paletteSlice[palOffset];
                    byte g = paletteSlice[palOffset + 1];
                    byte r = paletteSlice[palOffset + 2];
                    byte rawA = paletteSlice[palOffset + 3];

                    byte a = NormalizeAlpha(rawA, maxAlpha, isTransparentIndex: palIdx == 0);
                    if (a > 0) hasVisiblePixel = true;

                    int dstPixel = dstRow + x * 4;
                    bgra[dstPixel] = b;
                    bgra[dstPixel + 1] = g;
                    bgra[dstPixel + 2] = r;
                    bgra[dstPixel + 3] = a;
                }
            }
        }
        else if (biBitCount == 32)
        {
            int pixelBase = headerBase + 40;
            if (pixelBase + 32 * 32 * 4 > record.Length) return null;

            var pixelSlice = record.Slice(pixelBase, 32 * 32 * 4);

            byte maxAlpha = 0;
            for (int i = 0; i < 32 * 32; i++)
            {
                byte a = pixelSlice[i * 4 + 3];
                if (a > maxAlpha) maxAlpha = a;
            }

            for (int y = 0; y < 32; y++)
            {
                int srcRow = (isBottomUp ? (31 - y) : y) * 32 * 4;
                int dstRow = y * 32 * 4;

                for (int x = 0; x < 32; x++)
                {
                    int srcPixel = srcRow + x * 4;
                    int dstPixel = dstRow + x * 4;

                    byte b = pixelSlice[srcPixel];
                    byte g = pixelSlice[srcPixel + 1];
                    byte r = pixelSlice[srcPixel + 2];
                    byte rawA = pixelSlice[srcPixel + 3];

                    byte a = NormalizeAlpha(rawA, maxAlpha, isTransparentIndex: false);
                    if (a > 0) hasVisiblePixel = true;

                    bgra[dstPixel] = b;
                    bgra[dstPixel + 1] = g;
                    bgra[dstPixel + 2] = r;
                    bgra[dstPixel + 3] = a;
                }
            }
        }
        else
        {
            return null;
        }

        if (!hasVisiblePixel) return null;

        var bitmap = BitmapSource.Create(
            32, 32,
            96, 96,
            PixelFormats.Bgra32,
            null,
            bgra,
            32 * 4);

        bitmap.Freeze();
        return bitmap;
    }

    private static bool IsValidIconHeader(ReadOnlySpan<byte> record, int pos)
    {
        if (pos < 0 || pos + 40 > record.Length) return false;

        int biSize = BinaryPrimitives.ReadInt32LittleEndian(record.Slice(pos, 4));
        int biWidth = BinaryPrimitives.ReadInt32LittleEndian(record.Slice(pos + 4, 4));
        int biHeight = BinaryPrimitives.ReadInt32LittleEndian(record.Slice(pos + 8, 4));
        ushort biPlanes = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(pos + 12, 2));
        ushort biBitCount = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(pos + 14, 2));

        return biSize == 40 &&
               biWidth == 32 &&
               Math.Abs(biHeight) == 32 &&
               biPlanes == 1 &&
               (biBitCount == 8 || biBitCount == 32);
    }

    private static int FindIconHeaderOffset(ReadOnlySpan<byte> record)
    {
        // レコード内の BITMAPINFOHEADER 先頭 (biSize=40, biWidth=32) をフォールバック検索
        ReadOnlySpan<byte> signature = [0x28, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x00];
        int searchStart = 0x200;
        while (searchStart + 40 <= record.Length)
        {
            int rel = record[searchStart..].IndexOf(signature);
            if (rel < 0) return -1;

            int candidate = searchStart + rel;
            if (IsValidIconHeader(record, candidate)) return candidate;

            searchStart = candidate + 4;
        }
        return -1;
    }

    private static byte NormalizeAlpha(byte rawA, byte maxAlpha, bool isTransparentIndex)
    {
        if (maxAlpha == 0)
        {
            return isTransparentIndex ? (byte)0 : (byte)255;
        }
        if (maxAlpha <= 0x80)
        {
            return rawA >= 0x80 ? (byte)255 : (byte)(rawA * 2);
        }
        return rawA;
    }

    private bool TryGetEntry(uint code, out AutoTranslateEntry entry)
    {
        if (_entries.TryGetValue(code, out entry!))
        {
            return true;
        }

        // 定型文(0x02)・アイテム(0x07)で別言語バイト(0x01〜0x04)だった場合、現在の辞書言語へ正規化して解決
        byte type = (byte)(code >> 24);
        byte lang = (byte)((code >> 16) & 0xFF);
        byte activeLang = ActiveLangByte;

        if ((type == 0x02 || type == 0x07) && lang is >= 0x01 and <= 0x04 && lang != activeLang)
        {
            uint mappedCode = (code & 0xFF00FFFFu) | ((uint)activeLang << 16);
            if (_entries.TryGetValue(mappedCode, out entry!))
            {
                return true;
            }
        }

        entry = default!;
        return false;
    }

    public bool TryResolve(uint code, out string text)
    {
        if (TryGetEntry(code, out var entry))
        {
            text = entry.Text;
            return true;
        }
        text = string.Empty;
        return false;
    }

    public bool IsAmbiguous(uint code)
    {
        return TryGetEntry(code, out var entry) &&
               _textToCodes.TryGetValue(entry.Text, out var list) &&
               list.Count > 1;
    }

    private string FormatUnknown(uint code)
    {
        return CurrentLanguage == DictionaryLanguage.English
            ? $"【AT:{code:X8}】"
            : $"【定型文:{code:X8}】";
    }

    public string FormatForDisplay(uint code)
    {
        return TryGetEntry(code, out var entry)
            ? $"【{entry.Text}】"
            : FormatUnknown(code);
    }

    public string FormatForEditing(uint code)
    {
        if (!TryGetEntry(code, out var entry))
        {
            return FormatUnknown(code);
        }

        return IsAmbiguous(entry.Code)
            ? $"【{entry.Text}#{code:X8}】"
            : $"【{entry.Text}】";
    }

    public bool TryResolveCodeFromToken(string tokenInner, out uint code, out bool isAmbiguous)
    {
        code = 0;
        isAmbiguous = false;
        if (string.IsNullOrEmpty(tokenInner)) return false;

        const string jpRawPrefix = "定型文:";
        if (tokenInner.StartsWith(jpRawPrefix, StringComparison.Ordinal) &&
            tokenInner.Length == jpRawPrefix.Length + 8 &&
            uint.TryParse(tokenInner.AsSpan(jpRawPrefix.Length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
        {
            return true;
        }

        const string enRawPrefix = "AT:";
        if (tokenInner.StartsWith(enRawPrefix, StringComparison.OrdinalIgnoreCase) &&
            tokenInner.Length == enRawPrefix.Length + 8 &&
            uint.TryParse(tokenInner.AsSpan(enRawPrefix.Length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
        {
            return true;
        }

        if (tokenInner.Length >= 10 &&
            tokenInner[^9] == '#' &&
            uint.TryParse(tokenInner.AsSpan(tokenInner.Length - 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
        {
            return true;
        }

        if (_textToCodes.TryGetValue(tokenInner, out var candidates))
        {
            if (candidates.Count == 1)
            {
                code = candidates[0];
                return true;
            }

            if (candidates.Count > 1)
            {
                isAmbiguous = true;
                return false;
            }
        }

        if (_textToCodesIgnoreCase.TryGetValue(tokenInner, out var ciCandidates))
        {
            if (ciCandidates.Count == 1)
            {
                code = ciCandidates[0];
                return true;
            }

            if (ciCandidates.Count > 1)
            {
                isAmbiguous = true;
                return false;
            }
        }

        return false;
    }

    public List<AutoTranslateEntry> Search(string query, string? categoryFilter = null, int maxResults = 200)
    {
        string normQuery = NormalizeForSearch(query);
        bool hasCategory = !string.IsNullOrWhiteSpace(categoryFilter) &&
                           categoryFilter != "すべて" &&
                           !string.Equals(categoryFilter, "All", StringComparison.OrdinalIgnoreCase);

        var exactOrPrefix = new List<AutoTranslateEntry>();
        var contains = new List<AutoTranslateEntry>();

        foreach (var entry in _allEntries)
        {
            if (hasCategory && !string.Equals(entry.Category, categoryFilter, StringComparison.Ordinal))
            {
                continue;
            }

            if (normQuery.Length == 0)
            {
                exactOrPrefix.Add(entry);
                if (exactOrPrefix.Count >= maxResults) break;
                continue;
            }

            if (entry.NormalizedText.StartsWith(normQuery, StringComparison.Ordinal) ||
                entry.NormalizedReading.StartsWith(normQuery, StringComparison.Ordinal))
            {
                exactOrPrefix.Add(entry);
            }
            else if (entry.NormalizedText.Contains(normQuery, StringComparison.Ordinal) ||
                     entry.NormalizedReading.Contains(normQuery, StringComparison.Ordinal))
            {
                contains.Add(entry);
            }
        }

        var results = new List<AutoTranslateEntry>(Math.Min(maxResults, exactOrPrefix.Count + contains.Count));
        results.AddRange(exactOrPrefix.OrderBy(e => e.IsItem).ThenBy(e => e.Text.Length).Take(maxResults));

        int remain = maxResults - results.Count;
        if (remain > 0)
        {
            results.AddRange(contains.OrderBy(e => e.IsItem).ThenBy(e => e.Text.Length).Take(remain));
        }

        return results;
    }

    public bool TryLoadFromHintPath(string? hintPath, DictionaryLanguage? language = null)
    {
        var targetLanguage = language ?? CurrentLanguage;
        string? ff11Root = FindFf11Root(hintPath);
        if (ff11Root == null)
        {
            CurrentLanguage = targetLanguage;
            return false;
        }

        if (string.Equals(LoadedFf11Root, ff11Root, StringComparison.OrdinalIgnoreCase) &&
            CurrentLanguage == targetLanguage &&
            _entries.Count > 0)
        {
            return true;
        }

        LoadFromFf11Root(ff11Root, targetLanguage);
        return _entries.Count > 0;
    }

    public bool SwitchLanguage(DictionaryLanguage language)
    {
        if (CurrentLanguage == language && _entries.Count > 0)
        {
            return true;
        }

        CurrentLanguage = language;
        if (string.IsNullOrEmpty(LoadedFf11Root))
        {
            return false;
        }

        LoadFromFf11Root(LoadedFf11Root, language);
        return _entries.Count > 0;
    }

    private static string? FindFf11Root(string? hintPath)
    {
        return Ff11InstallDetector.ResolveFf11Root(hintPath);
    }

    private void LoadFromFf11Root(string ff11Root, DictionaryLanguage language)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var sjis = Encoding.GetEncoding("shift_jis");

        var datSet = language == DictionaryLanguage.English ? EnglishDatSet : JapaneseDatSet;

        _entries.Clear();
        _textToCodes.Clear();
        _textToCodesIgnoreCase.Clear();
        _allEntries.Clear();
        _categories.Clear();
        _itemLocations.Clear();
        _iconCache.Clear();
        StandardCount = 0;
        ItemCount = 0;
        LoadedFf11Root = ff11Root;
        CurrentLanguage = language;

        var categorySet = new HashSet<string>(StringComparer.Ordinal);

        // 1. 通常定型文 (0x02) + 参照先 d_msg マスターの読み込み
        string mainDat = Path.Combine(ff11Root, datSet.MainAutoTranslateDat);
        if (File.Exists(mainDat))
        {
            string[] areas = ReadDMsgStrings(Path.Combine(ff11Root, datSet.AreaDMsgDat), sjis);
            string[] jobs = ReadDMsgStrings(Path.Combine(ff11Root, datSet.JobDMsgDat), sjis);
            string[] abilities = ReadDMsgStrings(Path.Combine(ff11Root, datSet.AbilityDMsgDat), sjis);
            string[] spells = ReadDMsgStrings(Path.Combine(ff11Root, datSet.SpellDMsgDat), sjis);

            var rawEntries = ParseAutoTranslateDat(mainDat, datSet.LangByte, sjis);
            foreach (var (code, rawText, reading, category) in rawEntries)
            {
                string resolved = ResolveReferenceTag(rawText, areas, spells, jobs, abilities);
                if (string.IsNullOrWhiteSpace(resolved)) continue;

                AddEntry(code, resolved, reading, category, isItem: false, categorySet);
                StandardCount++;
            }
        }

        // 2. アイテム名 (0x07) の読み込み & アイコン位置のインデックス登録
        foreach (var (relPath, category) in datSet.ItemDats)
        {
            string fullPath = Path.Combine(ff11Root, relPath);
            if (!File.Exists(fullPath)) continue;

            LoadItemDat(fullPath, datSet.LangByte, category, sjis, categorySet);
        }
    }

    private void AddEntry(
        uint code,
        string text,
        string reading,
        string category,
        bool isItem,
        HashSet<string> categorySet)
    {
        if (_entries.ContainsKey(code)) return;

        var entry = new AutoTranslateEntry(
            Code: code,
            Text: text,
            Reading: reading,
            Category: category,
            IsItem: isItem,
            NormalizedText: NormalizeForSearch(text),
            NormalizedReading: NormalizeForSearch(reading));

        _entries[code] = entry;
        _allEntries.Add(entry);

        if (!_textToCodes.TryGetValue(text, out var codeList))
        {
            codeList = [];
            _textToCodes[text] = codeList;
        }
        codeList.Add(code);

        if (!_textToCodesIgnoreCase.TryGetValue(text, out var ciList))
        {
            ciList = [];
            _textToCodesIgnoreCase[text] = ciList;
        }
        ciList.Add(code);

        if (categorySet.Add(category))
        {
            _categories.Add(category);
        }
    }

    private void LoadItemDat(string path, byte langByte, string category, Encoding sjis, HashSet<string> categorySet)
    {
        byte[] allBytes = File.ReadAllBytes(path);
        int recordCount = allBytes.Length / ItemRecordSize;
        Span<byte> dec = stackalloc byte[0x180];

        for (int i = 0; i < recordCount; i++)
        {
            int offset = i * ItemRecordSize;
            DecodeRor5(allBytes.AsSpan(offset, dec.Length), dec);

            uint id = BinaryPrimitives.ReadUInt32LittleEndian(dec[..4]);
            if (id == 0 || id > 0xFFFF) continue;

            ushort itemId = (ushort)id;
            _itemLocations.TryAdd(itemId, (path, offset));

            int markerIdx = dec.IndexOf(StringHeaderMarker);
            if (markerIdx < 0) continue;

            var textSlice = dec[(markerIdx + StringHeaderMarker.Length)..];
            int nullIdx = textSlice.IndexOf((byte)0x00);
            var nameBytes = nullIdx >= 0 ? textSlice[..nullIdx] : textSlice;
            if (nameBytes.Length == 0) continue;

            string name = sjis.GetString(nameBytes);
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == "(空き)" || name == "(NULL)") continue;

            uint code = 0x07000000u | ((uint)langByte << 16) | id;
            int before = _entries.Count;
            AddEntry(code, name, string.Empty, category, isItem: true, categorySet);
            if (_entries.Count > before) ItemCount++;
        }
    }

    private static string ResolveReferenceTag(
        string rawText,
        string[] areas,
        string[] spells,
        string[] jobs,
        string[] abilities)
    {
        if (rawText.Length < 3 || rawText[0] != '@') return rawText;

        if (!int.TryParse(rawText.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int id) || id < 0)
        {
            return rawText;
        }

        string[]? table = rawText[1] switch
        {
            'A' => areas,
            'C' => spells,
            'J' => jobs,
            'Y' => abilities,
            _ => null
        };

        if (table != null && id < table.Length && !string.IsNullOrWhiteSpace(table[id]))
        {
            return table[id];
        }

        return rawText;
    }

    private static List<(uint Code, string Text, string Reading, string Category)> ParseAutoTranslateDat(
        string path,
        byte expectedLangByte,
        Encoding sjis)
    {
        var list = new List<(uint, string, string, string)>();
        byte[] data = File.ReadAllBytes(path);
        int offset = 0;

        while (offset + 76 <= data.Length)
        {
            if (data[offset] != 0x02 || data[offset + 1] != expectedLangByte || data[offset + 3] != 0x00) break;

            byte groupId = data[offset + 2];
            string categoryName = DecodeNullTerminated(data.AsSpan(offset + 4, 32), sjis);
            if (string.IsNullOrWhiteSpace(categoryName))
            {
                categoryName = expectedLangByte == 0x02
                    ? $"Auto-Translate 0x{groupId:X2}"
                    : $"定型文グループ 0x{groupId:X2}";
            }

            uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 68, 4));
            uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 72, 4));
            int pos = offset + 76;
            int nextCategory = pos + (int)dataSize;
            if (nextCategory > data.Length || dataSize == 0) break;

            for (int i = 0; i < entryCount && pos + 5 <= nextCategory; i++)
            {
                byte eType = data[pos];
                byte eLang = data[pos + 1];
                byte eGroup = data[pos + 2];
                byte eId = data[pos + 3];
                int textLen = data[pos + 4];
                pos += 5;

                if (eType != 0x02 || pos + textLen > nextCategory) break;

                string text = DecodeNullTerminated(data.AsSpan(pos, textLen), sjis);
                pos += textLen;

                string reading = string.Empty;
                if (eLang == 0x01 && pos < nextCategory)
                {
                    int readingLen = data[pos];
                    pos += 1;
                    if (pos + readingLen <= nextCategory)
                    {
                        reading = DecodeNullTerminated(data.AsSpan(pos, readingLen), sjis);
                    }
                    pos += readingLen;
                }

                uint code = ((uint)eType << 24) | ((uint)eLang << 16) | ((uint)eGroup << 8) | eId;
                list.Add((code, text, reading, categoryName));
            }

            offset = nextCategory;
        }

        return list;
    }

    private static string[] ReadDMsgStrings(string path, Encoding sjis)
    {
        if (!File.Exists(path)) return [];

        byte[] data = File.ReadAllBytes(path);
        if (data.Length < 64) return [];
        if (!data.AsSpan(0, 5).SequenceEqual("d_msg"u8)) return [];

        bool isEncrypted = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10, 2)) != 0;
        int headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(24, 4));
        int indexTableSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28, 4));
        int fixedEntrySize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32, 4));
        int entryCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(40, 4));

        if (entryCount <= 0 || headerSize < 64 || headerSize > data.Length) return [];

        var result = new string[entryCount];
        int dataStart = headerSize + indexTableSize;

        if (indexTableSize > 0)
        {
            byte[] indexBuf = data.AsSpan(headerSize, Math.Min(indexTableSize, data.Length - headerSize)).ToArray();
            if (isEncrypted) XorInPlace(indexBuf);

            for (int i = 0; i < entryCount && (i + 1) * 8 <= indexBuf.Length; i++)
            {
                int relOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(indexBuf.AsSpan(i * 8, 4));
                int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(indexBuf.AsSpan(i * 8 + 4, 4));
                if (len <= 0 || dataStart + relOffset + len > data.Length) continue;

                byte[] rec = data.AsSpan(dataStart + relOffset, len).ToArray();
                if (isEncrypted) XorInPlace(rec);
                result[i] = ExtractFirstDMsgString(rec, sjis);
            }
        }
        else if (fixedEntrySize > 0)
        {
            for (int i = 0; i < entryCount; i++)
            {
                int offset = dataStart + i * fixedEntrySize;
                if (offset + fixedEntrySize > data.Length) break;

                byte[] rec = data.AsSpan(offset, fixedEntrySize).ToArray();
                if (isEncrypted) XorInPlace(rec);
                result[i] = ExtractFirstDMsgString(rec, sjis);
            }
        }

        return result;
    }

    private static string ExtractFirstDMsgString(ReadOnlySpan<byte> rec, Encoding sjis)
    {
        if (rec.Length < 12) return string.Empty;

        uint fieldCount = BinaryPrimitives.ReadUInt32LittleEndian(rec[..4]);
        if (fieldCount == 0 || fieldCount > 64 || 4 + fieldCount * 8 > rec.Length)
        {
            return string.Empty;
        }

        for (int f = 0; f < fieldCount; f++)
        {
            int metaPos = 4 + f * 8;
            int fOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(metaPos, 4));
            uint fType = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(metaPos + 4, 4));

            if (fType != 0 || fOffset < 0 || fOffset >= rec.Length) continue;

            var slice = rec[fOffset..];
            if (slice.Length >= 28 && slice[0] == 0x01 && slice[1] == 0x00 && slice[2] == 0x00 && slice[3] == 0x00)
            {
                slice = slice[28..];
            }

            int nullIdx = slice.IndexOf((byte)0x00);
            var textBytes = nullIdx >= 0 ? slice[..nullIdx] : slice;
            if (textBytes.Length == 0) continue;

            return sjis.GetString(textBytes);
        }

        return string.Empty;
    }

    private static void DecodeRor5(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        for (int i = 0; i < src.Length; i++)
        {
            byte b = src[i];
            dst[i] = (byte)((b >> 5) | (b << 3));
        }
    }

    private static void XorInPlace(byte[] buffer)
    {
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] ^= 0xFF;
        }
    }

    private static string DecodeNullTerminated(ReadOnlySpan<byte> span, Encoding sjis)
    {
        int nullIdx = span.IndexOf((byte)0x00);
        var slice = nullIdx >= 0 ? span[..nullIdx] : span;
        return slice.Length > 0 ? sjis.GetString(slice) : string.Empty;
    }

    private static byte[] CreateStringHeaderMarker()
    {
        var buf = new byte[28];
        buf[0] = 0x01;
        return buf;
    }

    public static string NormalizeForSearch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        string nfkc = input.Trim().Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var sb = new StringBuilder(nfkc.Length);
        foreach (char c in nfkc)
        {
            if (c >= '\u30A1' && c <= '\u30F6')
            {
                sb.Append((char)(c - 0x60));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}