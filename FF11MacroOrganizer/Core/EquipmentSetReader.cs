using System.IO;
using System.Text;

namespace FF11MacroOrganizer.Core;

public enum EquipmentSlotAction : byte
{
    None = 0,
    Equip = 1,
    Unequip = 2
}

public sealed record EquipmentSlotEntry(
    int SlotId,
    EquipmentSlotAction Action,
    byte StorageId,
    byte BagIndex,
    ushort ItemId)
{
    public bool IsEmpty => Action == EquipmentSlotAction.None;
}

public sealed class EquipmentSetEntry
{
    public int SetNumber { get; }
    public string RawName { get; }
    public EquipmentSlotEntry[] Slots { get; }

    public EquipmentSetEntry(int setNumber, string rawName, EquipmentSlotEntry[] slots)
    {
        SetNumber = setNumber;
        RawName = rawName;
        Slots = slots;
    }

    public string DisplayName => string.IsNullOrWhiteSpace(RawName) ? $"Set{SetNumber:D3}" : RawName;
    public bool HasAnyEntry => Slots.Any(s => !s.IsEmpty);
}

public sealed class EquipmentSetCollection
{
    public IReadOnlyList<EquipmentSetEntry> Sets { get; }
    public bool HasAnyFile { get; }

    public EquipmentSetCollection(IReadOnlyList<EquipmentSetEntry> sets, bool hasAnyFile)
    {
        Sets = sets;
        HasAnyFile = hasAnyFile;
    }

    public IReadOnlyList<EquipmentSetEntry> GetPage(int pageNumber)
    {
        int start = Math.Clamp(pageNumber - 1, 0, EquipmentSetReader.PageCount - 1) * EquipmentSetReader.SetsPerPage;
        var result = new EquipmentSetEntry[EquipmentSetReader.SetsPerPage];
        for (int i = 0; i < EquipmentSetReader.SetsPerPage; i++)
        {
            result[i] = Sets[start + i];
        }
        return result;
    }
}

public static class EquipmentSetReader
{
    public const int PageCount = 10;
    public const int SetsPerPage = 20;
    public const int TotalSets = PageCount * SetsPerPage;
    public const int HeaderSize = 24;
    public const int NameLength = 16;
    public const int SlotCount = 16;
    public const int BytesPerSlot = 4;
    public const int EntrySize = NameLength + SlotCount * BytesPerSlot; // 80 bytes

    /// <summary>
    /// FF11 の装備画面（4x4 グリッド）の表示順に対応する内部スロットID
    /// </summary>
    public static readonly int[] GridDisplayOrder =
    [
        0,  1,  2,  3,  // Main, Sub, Range, Ammo
        4,  9,  11, 12, // Head, Neck, L.Ear, R.Ear
        5,  6,  13, 14, // Body, Hands, L.Ring, R.Ring
        15, 10, 7,  8   // Back, Waist, Legs, Feet
    ];

    private static readonly Encoding ShiftJis;

    static EquipmentSetReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ShiftJis = Encoding.GetEncoding(932);
    }

    /// <summary>
    /// 現在のアクティブ言語に対応する部位名を取得する
    /// </summary>
    public static string GetSlotName(int slotId)
    {
        string key = $"EquipSlot_{slotId}";
        return Loc.Instance[key];
    }

    /// <summary>
    /// 現在のアクティブ言語に対応するバッグ名を取得する
    /// </summary>
    public static string GetStorageName(byte storageId)
    {
        string key = $"Storage_{storageId}";
        string name = Loc.Instance[key];
        return !string.IsNullOrEmpty(name) ? name : $"Bag({storageId})";
    }

    public static EquipmentSetCollection LoadFromCharacterFolder(string characterDir)
    {
        var sets = new EquipmentSetEntry[TotalSets];
        bool hasAnyFile = false;

        for (int fileIdx = 0; fileIdx < PageCount; fileIdx++)
        {
            string path = Path.Combine(characterDir, $"es{fileIdx}.dat");
            byte[]? data = null;

            if (File.Exists(path))
            {
                try
                {
                    data = File.ReadAllBytes(path);
                    hasAnyFile = true;
                }
                catch
                {
                    data = null;
                }
            }

            for (int localIdx = 0; localIdx < SetsPerPage; localIdx++)
            {
                int setNumber = fileIdx * SetsPerPage + localIdx + 1;
                int offset = HeaderSize + localIdx * EntrySize;

                if (data != null && offset + EntrySize <= data.Length)
                {
                    sets[setNumber - 1] = ParseEntry(setNumber, data, offset);
                }
                else
                {
                    sets[setNumber - 1] = CreateEmptyEntry(setNumber);
                }
            }
        }

        return new EquipmentSetCollection(sets, hasAnyFile);
    }

    private static EquipmentSetEntry ParseEntry(int setNumber, byte[] data, int offset)
    {
        int nameLen = 0;
        while (nameLen < NameLength && data[offset + nameLen] != 0)
        {
            nameLen++;
        }

        string rawName = nameLen > 0
            ? ShiftJis.GetString(data, offset, nameLen).TrimEnd()
            : string.Empty;

        var slots = new EquipmentSlotEntry[SlotCount];
        int slotBase = offset + NameLength;

        for (int slotId = 0; slotId < SlotCount; slotId++)
        {
            int o = slotBase + slotId * BytesPerSlot;
            byte b0 = data[o];
            byte bagIndex = data[o + 1];
            ushort itemId = (ushort)(data[o + 2] | (data[o + 3] << 8));

            byte rawFlag = (byte)(b0 & 0x03);
            byte storageId = (byte)(b0 >> 2);

            EquipmentSlotAction action = rawFlag switch
            {
                1 when itemId != 0 => EquipmentSlotAction.Equip,
                2 => EquipmentSlotAction.Unequip,
                _ => EquipmentSlotAction.None
            };

            slots[slotId] = new EquipmentSlotEntry(slotId, action, storageId, bagIndex, itemId);
        }

        return new EquipmentSetEntry(setNumber, rawName, slots);
    }

    private static EquipmentSetEntry CreateEmptyEntry(int setNumber)
    {
        var slots = new EquipmentSlotEntry[SlotCount];
        for (int i = 0; i < SlotCount; i++)
        {
            slots[i] = new EquipmentSlotEntry(i, EquipmentSlotAction.None, 0, 0, 0);
        }
        return new EquipmentSetEntry(setNumber, string.Empty, slots);
    }
}