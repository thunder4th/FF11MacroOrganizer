using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FF11MacroOrganizer.Core;

public sealed class AppSettingsData
{
    public string? LastFolder { get; set; }
    public string PaneMode { get; set; } = "dual";
    public string? Language { get; set; }
    public Dictionary<string, string> CharacterNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class AppSettingsStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _baseDir;
    private readonly string _settingsPath;
    private AppSettingsData _data = new();

    public AppSettingsStore(string? baseDirectory = null)
    {
        _baseDir = baseDirectory ?? AppContext.BaseDirectory;
        _settingsPath = Path.Combine(_baseDir, "settings.json");
    }

    public string? LastFolder => _data.LastFolder;
    public string? Language => _data.Language;
    public bool IsSinglePane => string.Equals(_data.PaneMode, "single", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// settings.json を読み込む。存在しない場合は旧設定ファイル群から自動移行する。
    /// </summary>
    public void Load()
    {
        if (File.Exists(_settingsPath))
        {
            _data = LoadFromSettingsJson() ?? new AppSettingsData();
            return;
        }

        _data = new AppSettingsData();
        if (TryMigrateLegacyFiles(_data))
        {
            // settings.json の書き出しに成功した場合のみ旧ファイルを削除する
            if (TrySave())
            {
                DeleteLegacyFiles();
            }
        }
    }

    public void SetLastFolder(string? folderPath)
    {
        string? normalized = string.IsNullOrWhiteSpace(folderPath) ? null : folderPath.Trim();
        if (string.Equals(_data.LastFolder, normalized, StringComparison.Ordinal)) return;

        _data.LastFolder = normalized;
        TrySave();
    }

    public void SetPaneMode(bool isSinglePane)
    {
        string next = isSinglePane ? "single" : "dual";
        if (string.Equals(_data.PaneMode, next, StringComparison.OrdinalIgnoreCase)) return;

        _data.PaneMode = next;
        TrySave();
    }

    public void SetLanguage(string? languageCode)
    {
        string? normalized = string.IsNullOrWhiteSpace(languageCode) ? null : languageCode.Trim();
        if (string.Equals(_data.Language, normalized, StringComparison.OrdinalIgnoreCase)) return;

        _data.Language = normalized;
        TrySave();
    }

    public void ApplyCharacterNames(IEnumerable<CharacterMacroStore> characters)
    {
        foreach (var ch in characters)
        {
            if (_data.CharacterNames.TryGetValue(ch.CharacterId, out var customName) &&
                !string.IsNullOrWhiteSpace(customName))
            {
                ch.SetCustomCharacterName(customName);
            }
            else
            {
                ch.SetCustomCharacterName(null);
            }
        }
    }

    /// <summary>
    /// キャラ表示名を設定・解除し、即座に settings.json へ保存する（失敗時は例外送出＆メモリ側ロールバック）
    /// </summary>
    public void SetCharacterName(string characterId, string? customName)
    {
        if (string.IsNullOrWhiteSpace(characterId)) return;

        bool hadPrev = _data.CharacterNames.TryGetValue(characterId, out var prevValue);
        string? trimmed = string.IsNullOrWhiteSpace(customName) ? null : customName.Trim();

        if (trimmed == null)
        {
            _data.CharacterNames.Remove(characterId);
        }
        else
        {
            _data.CharacterNames[characterId] = trimmed;
        }

        try
        {
            Save();
        }
        catch
        {
            if (hadPrev && prevValue != null)
            {
                _data.CharacterNames[characterId] = prevValue;
            }
            else
            {
                _data.CharacterNames.Remove(characterId);
            }
            throw;
        }
    }

    /// <summary>
    /// 一時ファイル経由でアトミックに書き出す
    /// </summary>
    public void Save()
    {
        string? dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmpPath = _settingsPath + ".tmp";
        string json = JsonSerializer.Serialize(_data, JsonOptions);
        File.WriteAllText(tmpPath, json, Utf8NoBom);
        File.Move(tmpPath, _settingsPath, overwrite: true);
    }

    public bool TrySave()
    {
        try
        {
            Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private AppSettingsData? LoadFromSettingsJson()
    {
        try
        {
            string json = File.ReadAllText(_settingsPath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<AppSettingsData>(json, JsonOptions);
            if (loaded == null) return null;

            // デシリアライズ直後は大文字小文字区別ありになるため IgnoreCase で作り直す
            var normalizedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (loaded.CharacterNames != null)
            {
                foreach (var (key, value) in loaded.CharacterNames)
                {
                    if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                    {
                        normalizedNames[key.Trim()] = value.Trim();
                    }
                }
            }

            loaded.CharacterNames = normalizedNames;
            loaded.PaneMode = string.Equals(loaded.PaneMode, "single", StringComparison.OrdinalIgnoreCase)
                ? "single"
                : "dual";
            return loaded;
        }
        catch
        {
            return null;
        }
    }

    private bool TryMigrateLegacyFiles(AppSettingsData target)
    {
        bool migrated = false;

        string? lastFolder = ReadTrimmedText(Path.Combine(_baseDir, "last_folder.txt"));
        if (lastFolder != null)
        {
            target.LastFolder = lastFolder;
            migrated = true;
        }

        string? paneMode = ReadTrimmedText(Path.Combine(_baseDir, "pane_mode.txt"));
        if (paneMode != null)
        {
            target.PaneMode = string.Equals(paneMode, "single", StringComparison.OrdinalIgnoreCase)
                ? "single"
                : "dual";
            migrated = true;
        }

        string? lang = ReadTrimmedText(Path.Combine(_baseDir, "language.txt"));
        if (lang != null)
        {
            target.Language = lang;
            migrated = true;
        }

        string legacyCharNamesPath = Path.Combine(_baseDir, "character_names.json");
        if (File.Exists(legacyCharNamesPath))
        {
            migrated = true;
            TryLoadLegacyCharacterNames(legacyCharNamesPath, target.CharacterNames);
        }

        return migrated;
    }

    private static void TryLoadLegacyCharacterNames(string path, Dictionary<string, string> dest)
    {
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    string? val = prop.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(prop.Name) && !string.IsNullOrWhiteSpace(val))
                    {
                        dest[prop.Name.Trim()] = val.Trim();
                    }
                }
                else if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    // ネスト形式 ({ "names": { "id": "name" } } 等) にも対応
                    foreach (var inner in prop.Value.EnumerateObject())
                    {
                        if (inner.Value.ValueKind != JsonValueKind.String) continue;
                        string? val = inner.Value.GetString();
                        if (!string.IsNullOrWhiteSpace(inner.Name) && !string.IsNullOrWhiteSpace(val))
                        {
                            dest[inner.Name.Trim()] = val.Trim();
                        }
                    }
                }
            }
        }
        catch
        {
            // 旧 JSON が破損していても移行処理を継続
        }
    }

    private void DeleteLegacyFiles()
    {
        string[] legacyFiles =
        [
            "last_folder.txt",
            "pane_mode.txt",
            "language.txt",
            "character_names.json"
        ];

        foreach (string fileName in legacyFiles)
        {
            try
            {
                string fullPath = Path.Combine(_baseDir, fileName);
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }
            catch
            {
                // 削除できなくても動作に影響しないため無視
            }
        }
    }

    private static string? ReadTrimmedText(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path, Encoding.UTF8).Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }
}