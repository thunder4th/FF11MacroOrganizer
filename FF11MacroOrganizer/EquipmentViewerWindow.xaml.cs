using FF11MacroOrganizer.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FF11MacroOrganizer;

public partial class EquipmentViewerWindow : Window
{
    private sealed class SetListItemViewModel
    {
        public required EquipmentSetEntry Entry { get; init; }
        public required string NumberText { get; init; }
        public required string TitleText { get; init; }
        public bool IsEmpty => !Entry.HasAnyEntry;
    }

    private sealed class SlotCardVisual
    {
        public required int SlotId { get; init; }
        public required Border Container { get; init; }
        public required TextBlock TxtSlotName { get; init; }
        public required TextBlock TxtBagInfo { get; init; }
        public required Image ImgIcon { get; init; }
        public required TextBlock TxtItemName { get; init; }
    }

    private static readonly SolidColorBrush BrushNormalBorder = new(Color.FromRgb(0xE5, 0xE7, 0xEB));
    private static readonly SolidColorBrush BrushEmptyBorder = new(Color.FromRgb(0xF3, 0xF4, 0xF6));
    private static readonly SolidColorBrush BrushFilledBg = new(Color.FromRgb(0xFA, 0xFA, 0xFA));
    private static readonly SolidColorBrush BrushEmptyBg = new(Color.FromRgb(0xFC, 0xFC, 0xFC));
    private static readonly SolidColorBrush BrushItemNameFg = new(Color.FromRgb(0x11, 0x18, 0x27));
    private static readonly SolidColorBrush BrushUnequipFg = new(Color.FromRgb(0xDC, 0x26, 0x26));
    private static readonly SolidColorBrush BrushEmptyFg = new(Color.FromRgb(0x9C, 0xA3, 0xAF));

    private readonly IList<CharacterMacroStore> _characters;
    private readonly Func<CharacterMacroStore, string> _getFolderPath;
    private readonly SlotCardVisual[] _slotCards = new SlotCardVisual[EquipmentSetReader.SlotCount];

    private CharacterMacroStore? _currentCharacter;
    private EquipmentSetCollection? _currentCollection;
    private int _currentPage = 1;
    private bool _isUpdating;

    public EquipmentViewerWindow(
            IList<CharacterMacroStore> characters,
            CharacterMacroStore? initialCharacter,
            Func<CharacterMacroStore, string> getFolderPath)
    {
        InitializeComponent();

        _characters = characters;
        _getFolderPath = getFolderPath;

        InitializeSlotCards();
        PopulatePages();
        PopulateCharacters(initialCharacter);
    }

    private void InitializeSlotCards()
    {
        GridSlots.Children.Clear();

        // FF11 準拠の 4x4 表示順（0..15）
        foreach (int slotId in EquipmentSetReader.GridDisplayOrder)
        {
            var txtSlotName = new TextBlock
            {
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                VerticalAlignment = VerticalAlignment.Center
            };

            var txtBagInfo = new TextBlock
            {
                FontSize = 9,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            headerGrid.Children.Add(txtSlotName);
            headerGrid.Children.Add(txtBagInfo);

            var imgIcon = new Image
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(imgIcon, BitmapScalingMode.NearestNeighbor);

            var txtItemName = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };

            var bodyGrid = new Grid();
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(imgIcon, 0);
            Grid.SetColumn(txtItemName, 1);
            bodyGrid.Children.Add(imgIcon);
            bodyGrid.Children.Add(txtItemName);

            var contentStack = new Grid();
            contentStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(headerGrid, 0);
            Grid.SetRow(bodyGrid, 1);
            contentStack.Children.Add(headerGrid);
            contentStack.Children.Add(bodyGrid);

            var border = new Border
            {
                Margin = new Thickness(3),
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Background = BrushEmptyBg,
                BorderBrush = BrushNormalBorder,
                Child = contentStack
            };

            _slotCards[slotId] = new SlotCardVisual
            {
                SlotId = slotId,
                Container = border,
                TxtSlotName = txtSlotName,
                TxtBagInfo = txtBagInfo,
                ImgIcon = imgIcon,
                TxtItemName = txtItemName
            };

            GridSlots.Children.Add(border);
        }
    }

    private void PopulatePages()
    {
        CmbPage.Items.Clear();
        for (int p = 1; p <= EquipmentSetReader.PageCount; p++)
        {
            int start = (p - 1) * EquipmentSetReader.SetsPerPage + 1;
            int end = p * EquipmentSetReader.SetsPerPage;
            CmbPage.Items.Add(Loc.Instance.Format("EquipViewerPageFormat", p, start, end));
        }
        CmbPage.SelectedIndex = 0;
    }

    private void PopulateCharacters(CharacterMacroStore? selected)
    {
        _isUpdating = true;
        try
        {
            CmbChar.Items.Clear();
            foreach (var ch in _characters)
            {
                CmbChar.Items.Add(ch.DisplayName);
            }

            int targetIdx = selected != null ? _characters.IndexOf(selected) : 0;
            if (targetIdx < 0) targetIdx = 0;

            if (_characters.Count > 0)
            {
                CmbChar.SelectedIndex = targetIdx;
                _currentCharacter = _characters[targetIdx];
                LoadCurrentCharacterSets();
            }
        }
        finally
        {
            _isUpdating = false;
        }
    }

    public void SelectCharacter(CharacterMacroStore character)
    {
        int idx = _characters.IndexOf(character);
        if (idx >= 0 && idx != CmbChar.SelectedIndex)
        {
            CmbChar.SelectedIndex = idx;
        }
    }

    /// <summary>
    /// メイン画面側で言語が切り替わった際にリアルタイム再描画する
    /// </summary>
    public void RefreshLanguage()
    {
        int savedPage = _currentPage;
        int savedSetIdx = LstSets.SelectedIndex;

        _isUpdating = true;
        try
        {
            PopulatePages();
            CmbPage.SelectedIndex = savedPage - 1;
        }
        finally
        {
            _isUpdating = false;
        }

        RefreshPageList(restoreSelectedIndex: savedSetIdx);
    }

    private void LoadCurrentCharacterSets()
    {
        if (_currentCharacter == null)
        {
            _currentCollection = null;
            RefreshPageList();
            return;
        }

        string charDir = _getFolderPath(_currentCharacter);
        _currentCollection = EquipmentSetReader.LoadFromCharacterFolder(charDir);
        RefreshPageList();
    }

    private void RefreshPageList(int restoreSelectedIndex = 0)
    {
        LstSets.Items.Clear();
        if (_currentCollection == null)
        {
            ClearDetails();
            return;
        }

        var pageSets = _currentCollection.GetPage(_currentPage);

        foreach (var entry in pageSets)
        {
            var item = new ListBoxItem
            {
                Tag = entry,
                Content = CreateListItemContent(entry)
            };
            LstSets.Items.Add(item);
        }

        int targetIndex = Math.Clamp(restoreSelectedIndex, 0, LstSets.Items.Count - 1);
        if (LstSets.Items.Count > 0)
        {
            LstSets.SelectedIndex = targetIndex;
        }
        else
        {
            ClearDetails();
        }
    }

    private static UIElement CreateListItemContent(EquipmentSetEntry entry)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var numText = new TextBlock
        {
            Text = $"{entry.SetNumber:D3}",
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
            VerticalAlignment = VerticalAlignment.Center
        };

        var titleText = new TextBlock
        {
            Text = entry.DisplayName,
            FontSize = 12,
            FontWeight = entry.HasAnyEntry ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = entry.HasAnyEntry ? BrushItemNameFg : BrushEmptyFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        Grid.SetColumn(numText, 0);
        Grid.SetColumn(titleText, 1);
        grid.Children.Add(numText);
        grid.Children.Add(titleText);

        return grid;
    }

    private void LstSets_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LstSets.SelectedItem is ListBoxItem selected && selected.Tag is EquipmentSetEntry entry)
        {
            UpdateDetails(entry);
        }
        else
        {
            ClearDetails();
        }
    }

    private void UpdateDetails(EquipmentSetEntry entry)
    {
        TxtCurrentSetNumber.Text = $"[{entry.SetNumber:D3}]";
        TxtCurrentSetName.Text = entry.DisplayName;

        int equippedCount = 0;
        var dict = MacroBinaryCodec.Dictionary;

        for (int slotId = 0; slotId < EquipmentSetReader.SlotCount; slotId++)
        {
            var card = _slotCards[slotId];
            var slot = entry.Slots[slotId];

            card.TxtSlotName.Text = EquipmentSetReader.GetSlotName(slotId);

            switch (slot.Action)
            {
                case EquipmentSlotAction.Equip when slot.ItemId != 0:
                    equippedCount++;
                    string? itemName = dict.GetItemName(slot.ItemId) ?? $"Item #{slot.ItemId}";
                    string storageName = EquipmentSetReader.GetStorageName(slot.StorageId);

                    card.TxtItemName.Text = itemName;
                    card.TxtItemName.Foreground = BrushItemNameFg;
                    card.TxtItemName.ToolTip = itemName;

                    card.TxtBagInfo.Text = Loc.Instance.Format("EquipBagFormat", storageName, slot.BagIndex);
                    card.Container.Background = BrushFilledBg;
                    card.Container.BorderBrush = BrushNormalBorder;

                    var icon = dict.GetItemIcon(slot.ItemId);
                    card.ImgIcon.Source = icon;
                    card.ImgIcon.Visibility = icon != null ? Visibility.Visible : Visibility.Collapsed;
                    break;

                case EquipmentSlotAction.Unequip:
                    card.TxtItemName.Text = Loc.Instance["EquipActionUnequip"];
                    card.TxtItemName.Foreground = BrushUnequipFg;
                    card.TxtItemName.ToolTip = null;
                    card.TxtBagInfo.Text = "";
                    card.ImgIcon.Source = null;
                    card.ImgIcon.Visibility = Visibility.Collapsed;
                    card.Container.Background = BrushFilledBg;
                    card.Container.BorderBrush = BrushNormalBorder;
                    break;

                default:
                    card.TxtItemName.Text = Loc.Instance["EquipSlotEmpty"];
                    card.TxtItemName.Foreground = BrushEmptyFg;
                    card.TxtItemName.ToolTip = null;
                    card.TxtBagInfo.Text = "";
                    card.ImgIcon.Source = null;
                    card.ImgIcon.Visibility = Visibility.Collapsed;
                    card.Container.Background = BrushEmptyBg;
                    card.Container.BorderBrush = BrushEmptyBorder;
                    break;
            }
        }

        TxtEquippedCount.Text = Loc.Instance.Format("EquipViewerEquippedCount", equippedCount);
    }

    private void ClearDetails()
    {
        TxtCurrentSetNumber.Text = "";
        TxtCurrentSetName.Text = "";
        TxtEquippedCount.Text = "";

        for (int i = 0; i < EquipmentSetReader.SlotCount; i++)
        {
            var card = _slotCards[i];
            card.TxtSlotName.Text = EquipmentSetReader.GetSlotName(i);
            card.TxtBagInfo.Text = "";
            card.TxtItemName.Text = Loc.Instance["EquipSlotEmpty"];
            card.TxtItemName.Foreground = BrushEmptyFg;
            card.ImgIcon.Source = null;
            card.ImgIcon.Visibility = Visibility.Collapsed;
            card.Container.Background = BrushEmptyBg;
            card.Container.BorderBrush = BrushEmptyBorder;
        }
    }

    private void CmbChar_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdating || CmbChar.SelectedIndex < 0) return;
        _currentCharacter = _characters[CmbChar.SelectedIndex];
        LoadCurrentCharacterSets();
    }

    private void CmbPage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdating || CmbPage.SelectedIndex < 0) return;
        _currentPage = CmbPage.SelectedIndex + 1;
        RefreshPageList();
    }

    private void BtnPrevPage_Click(object sender, RoutedEventArgs e)
    {
        int next = (_currentPage - 2 + EquipmentSetReader.PageCount) % EquipmentSetReader.PageCount + 1;
        CmbPage.SelectedIndex = next - 1;
    }

    private void BtnNextPage_Click(object sender, RoutedEventArgs e)
    {
        int next = (_currentPage % EquipmentSetReader.PageCount) + 1;
        CmbPage.SelectedIndex = next - 1;
    }
}