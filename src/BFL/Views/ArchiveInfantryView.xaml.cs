using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>
/// 战地 5「步兵档案 · 配装修改」：编辑主武器/皮肤/瞄具、副武器/近战/配备/手雷与士兵角色（精英英雄）。
/// 配装真相源为 TONGA 的 loadouts.json：打开草稿时读取 loadouts.json 叠加显示，保存时经 GameLoadoutWriter 写回（游戏运行中拒写、写前备份）；
/// preset.txt 热注入已停用，枪械皮肤与瞄具按枪全局通用。
/// </summary>
public sealed partial class ArchiveInfantryView : UserControl
{
    private GameProfile _profile = new() { Family = GameFamily.BF5 };
    private OfflineCompanyState? _state;
    private string _playerName = "";
    private string _dataDir = "";
    private OfflineKitPreset _draft = new();
    private string _kitKey = "";
    private string _faction = "";
    private string _class = "";
    private bool _role2;
    private bool _syncDualRole = true;
    private string _sightFilter = "all";
    private bool _specExpanded;
    private bool _mirrorAllKits;
    private bool _initialized;
    private string _fileSnapshot = "";
    private string _displaySnapshot = "";
    private GameKitOverlayInfo? _gameOverlay;
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    // 本次 BFL 运行期间的内存草稿（不落盘）：切阵营/兵种再切回来仍保留改动；退出 BFL 未保存即作废。
    private static readonly Dictionary<string, OfflineKitPreset> SessionDrafts = new(StringComparer.Ordinal);
    private string SessionKey(string kitKey) => _playerName + "|" + kitKey;
    // 本次草稿中由玩家显式选「（未装备）」清空的非主武器槽（BFL 槽号），保存时仅清理这些槽的存档覆盖项。
    private readonly HashSet<string> _clearedSlots = new(StringComparer.Ordinal);
    // 按武器资产路径记忆当前草稿的专长勾选（Token 列表）：切枪不丢、不串枪，优先从游戏存档回显。
    private readonly Dictionary<string, List<string>> _specsByWeapon = new(StringComparer.OrdinalIgnoreCase);

    private void CacheSessionDraft()
    {
        if (string.IsNullOrWhiteSpace(_kitKey)) return;
        SessionDrafts[SessionKey(_kitKey)] = _draft.Clone();
        WeaponAppearanceService.UpdateFromDraft(_draft.Weapons.GetValueOrDefault("0"), _draft);
    }

    public ArchiveInfantryView()
    {
        InitializeComponent();
        ArchiveUi.AttachScrollToTop(PageScroll, ToTopButton);
        _initialized = true;
        _watchTimer.Tick += (_, _) => CheckExternalChange();
        Loaded += (_, _) => _watchTimer.Start();
        Unloaded += (_, _) => _watchTimer.Stop();
    }

    public void Bind(GameProfile profile, string playerName, Bf5ArchiveSnapshot? snapshot)
    {
        _profile = profile;
        _playerName = playerName;
        _dataDir = snapshot?.DataDirectory ?? Bf5ArchiveService.ResolveDataDirectory(profile) ?? Bf5ArchiveService.ResolveDataDirectoryLoose(profile) ?? "";
        _state = OfflineCompanyStateService.LoadForArchive();
        if (_state is null) { RenderUnavailable(); return; }

        var liveKey = _state.Status.Kit;
        var liveKit = _state.Kits.FirstOrDefault(k => k.Key == liveKey);
        if (string.IsNullOrWhiteSpace(_kitKey) || _state.Kits.All(k => k.Key != _kitKey))
        {
            _kitKey = liveKit?.Key ?? _state.Kits.FirstOrDefault()?.Key ?? "";
            if (liveKit is not null)
            {
                _faction = liveKit.Meta.Faction;
                _class = liveKit.Meta.Class;
                _role2 = liveKit.Meta.IsRole2;
            }
        }
        if (string.IsNullOrWhiteSpace(_faction) || _state.Kits.All(k => k.Meta.Faction != _faction))
            _faction = _state.Kits.FirstOrDefault()?.Meta.Faction ?? "";
        if (string.IsNullOrWhiteSpace(_class) || _state.Kits.All(k => k.Meta.Class != _class))
            _class = _state.Kits.FirstOrDefault(k => k.Meta.Faction == _faction)?.Meta.Class ?? "";

        LoadDraft();
        RenderAll();
    }

    private bool IsDirty => string.Equals(LoadoutPresetService.SerializePreset(_draft), _displaySnapshot, StringComparison.Ordinal) == false;

    private static string ReadKitSnapshot(string dataDir, string player, string kitKey)
    {
        if (string.IsNullOrWhiteSpace(dataDir) || string.IsNullOrWhiteSpace(player) || string.IsNullOrWhiteSpace(kitKey))
            return "";
        var (kits, _) = LoadoutPresetService.Read(dataDir);
        var saved = kits.GetValueOrDefault(player)?.GetValueOrDefault(kitKey);
        return saved is null ? "" : LoadoutPresetService.SerializePreset(saved);
    }

    private void CheckExternalChange()
    {
        // preset.txt 热注入已停用，配装只认游戏存档 loadouts.json，无需按插件预设做冲突检测。
    }

    private OfflineKitInfo? CurrentKit =>
        _state?.Kits.FirstOrDefault(k => k.Key == _kitKey);

    private OfflineWeaponInfo? SelectedPrimary
    {
        get
        {
            var kit = CurrentKit;
            if (kit is null) return null;
            var list = kit.Weapons.GetValueOrDefault("0") ?? [];
            var name = _draft.Weapons.GetValueOrDefault("0");
            var hit = list.FirstOrDefault(w => w.Name == name) ?? list.FirstOrDefault();
            return hit is null ? null : _state?.WeaponsCatalog.GetValueOrDefault(hit.Name);
        }
    }

    private void LoadDraft()
    {
        _draft = new OfflineKitPreset();
        _fileSnapshot = "";
        _displaySnapshot = "";
        _gameOverlay = null;
        _clearedSlots.Clear();
        if (string.IsNullOrWhiteSpace(_kitKey)) return;
        var (kits, _) = LoadoutPresetService.Read(_dataDir);
        var saved = kits.GetValueOrDefault(_playerName)?.GetValueOrDefault(_kitKey);
        if (saved is not null)
        {
            _draft = saved.Clone();
            _fileSnapshot = LoadoutPresetService.SerializePreset(saved);
        }

        // 2.1：游戏内保存的配装优先显示（loadouts.json）；游戏未记录的字段沿用 preset.txt / 默认。
        var kit = CurrentKit;
        if (_state is not null && kit is not null)
        {
            _gameOverlay = GameLoadoutService.GetKitOverlay(_kitKey, kit, _state);
            if (_gameOverlay is { HasRecord: true })
            {
                var ov = _gameOverlay.Overlay;
                foreach (var kv in ov.Weapons) _draft.Weapons[kv.Key] = kv.Value;
                if (!string.IsNullOrWhiteSpace(ov.Sight)) _draft.Sight = ov.Sight;
                if (!string.IsNullOrWhiteSpace(ov.Skin) || ov.PartSkins.Count > 0)
                {
                    _draft.Skin = ov.Skin;
                    _draft.PartSkins.Clear();
                    foreach (var kv in ov.PartSkins) _draft.PartSkins[kv.Key] = kv.Value;
                }
                if (ov.Char.HasValue) _draft.Char = ov.Char.Value;
            }
        }
        // 磁盘已保存内容作为脏检查基线；若本次运行期间改过该兵种，优先恢复内存草稿。
        _displaySnapshot = LoadoutPresetService.SerializePreset(_draft);
        var hasSession = SessionDrafts.TryGetValue(SessionKey(_kitKey), out var sessionDraft);
        if (hasSession && sessionDraft is not null)
            _draft = sessionDraft.Clone();
        // 从未保存过的新兵种默认把主武器设为界面当前选中的第一把，避免只改副装备/角色时主武器为空。
        if (string.IsNullOrWhiteSpace(_draft.Weapons.GetValueOrDefault("0"))
            && kit?.Weapons.GetValueOrDefault("0")?.FirstOrDefault() is { } defPrimary)
            _draft.Weapons["0"] = defPrimary.Name;

        // 专长：优先回显游戏存档 weapons[key].talents 对应的树节点；本次会话内存草稿优先。
        _specsByWeapon.Clear();
        if (_gameOverlay is { HasRecord: true })
            foreach (var kv in _gameOverlay.SpecTokensByWeapon)
                _specsByWeapon[kv.Key] = kv.Value.ToList();
        var primName = _draft.Weapons.GetValueOrDefault("0");
        if (!string.IsNullOrWhiteSpace(primName))
        {
            if (hasSession || !_specsByWeapon.ContainsKey(primName))
                _specsByWeapon[primName] = _draft.Specs.ToList();
            else
                _draft.Specs = _specsByWeapon[primName].ToList();
        }
        // 枪械皮肤（含分部位）与瞄具按枪全局通用（含本次未落盘的改动）。
        WeaponAppearanceService.ApplyWithSeed(_draft.Weapons.GetValueOrDefault("0"), _draft);
    }

    private void RenderUnavailable()
    {
        Root.Children.Clear();
        ArchiveUi.AddTitleTip(Root, "配装修改", "本机离线连队目录只读探测");
        ArchiveUi.AddEmpty(Root, "离线连队资料尚未缓存", OfflineCompanyStateService.DescribeUnavailable());
    }

    private void RenderAll()
    {
        if (!_initialized || _state is null) return;
        CacheSessionDraft();
        Root.Children.Clear();
        ArchiveUi.AddTitleTip(Root, "配装修改",
            "当前玩家 " + _playerName + " · 保存只写入游戏配装存档（需先关闭游戏，写前自动备份） · 枪皮肤与瞄具按枪全局通用"
            + (_gameOverlay is { HasRecord: true } ? " · 已载入游戏内配装（loadouts.json）" : "")
            + (OfflineCompanyStateService.LastLoadDegraded ? " · 当前为缓存浏览：" + OfflineCompanyStateService.LastLoadNote : ""));

        RenderActionBar();
        RenderFilterBar();
        var kit = CurrentKit;
        if (kit is null)
        {
            ArchiveUi.AddEmpty(Root, "未找到可用兵种", "离线连队目录中没有兵种槽位数据。");
            return;
        }

        Root.Children.Add(BuildLeftPanel(kit));
        Root.Children.Add(BuildRightPanel(kit));
    }

    private void RenderFilterBar()
    {
        if (_state is null) return;
        var bar = ArchiveUi.Card(12, 12);
        var stack = new StackPanel();
        var row1 = new WrapPanel { Orientation = Orientation.Horizontal };

        row1.Children.Add(ArchiveUi.Text("阵营", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 8, 0)));
        // 阵营、兵种、战斗角色是三个平行的索引条件：切任意一项都保留其余两项的当前选择。
        foreach (var fac in _state.Kits.Select(k => (k.Meta.Faction, k.Meta.FactionZh)).Distinct())
            row1.Children.Add(LoadoutUi.Seg(fac.FactionZh, fac.Faction == _faction, () =>
            {
                _faction = fac.Faction;
                SelectKit();
            }));

        row1.Children.Add(ArchiveUi.Text("兵种", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(14, 0, 8, 0)));
        foreach (var cls in _state.Kits.Select(k => (k.Meta.Class, k.Meta.ClassZh)).Distinct())
            row1.Children.Add(LoadoutUi.Seg(cls.ClassZh, cls.Class == _class, () =>
            {
                _class = cls.Class;
                SelectKit();
            }));

        stack.Children.Add(row1);
        var row2 = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        row2.Children.Add(ArchiveUi.Text("战斗角色", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 8, 0)));
        row2.Children.Add(LoadoutUi.Seg("轻步兵", !_role2, () => { _role2 = false; SelectKit(); }));
        row2.Children.Add(LoadoutUi.Seg("第二战斗角色", _role2, () => { _role2 = true; SelectKit(); }));

        var sync = new CheckBox
        {
            Content = "同步双战斗角色（局内切分支不重配）",
            IsChecked = _syncDualRole,
            Margin = new Thickness(18, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.5,
        };
        sync.SetResourceReference(ForegroundProperty, "TextPrimary");
        sync.Checked += (_, _) => _syncDualRole = true;
        sync.Unchecked += (_, _) => _syncDualRole = false;
        row2.Children.Add(sync);

        var mirror = new CheckBox
        {
            Content = "同步全部兵种/阵营（按可用武器自动匹配）",
            IsChecked = _mirrorAllKits,
            Margin = new Thickness(18, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.5,
        };
        mirror.SetResourceReference(ForegroundProperty, "TextPrimary");
        mirror.Checked += (_, _) => _mirrorAllKits = true;
        mirror.Unchecked += (_, _) => _mirrorAllKits = false;
        row2.Children.Add(mirror);

        stack.Children.Add(row2);
        bar.Child = stack;
        Root.Children.Add(bar);
    }

    private void SelectKit()
    {
        if (_state is null) return;
        var kit = _state.Kits.FirstOrDefault(k => k.Meta.Faction == _faction && k.Meta.Class == _class
                                                 && k.Meta.IsRole2 == _role2)
                  ?? _state.Kits.FirstOrDefault(k => k.Meta.Faction == _faction && k.Meta.Class == _class);
        if (kit is null) return;
        CacheSessionDraft();
        _kitKey = kit.Key;
        _faction = kit.Meta.Faction;
        _class = kit.Meta.Class;
        _role2 = kit.Meta.IsRole2;
        LoadDraft();
        RenderAll();
    }

    private Border BuildLeftPanel(OfflineKitInfo kit)
    {
        var card = ArchiveUi.Card(14, 12);
        var stack = new StackPanel();
        ArchiveUi.SubHeader(stack, "主武器 · 4 层专长 · 瞄具 · 涂装 · 近战与配备",
            ArchiveUi.Text(kit.Meta.Label, 11, "TextSecondary"));

        var primaries = kit.Weapons.GetValueOrDefault("0") ?? [];
        var combo = new ComboBox
        {
            Height = 28,
            Margin = new Thickness(8, 0, 0, 0),
            MinWidth = 240,
            FontSize = 11.5,
            Tag = _draft.Weapons.GetValueOrDefault("0"),
        };
        combo.SetResourceReference(Control.BackgroundProperty, "CardBg");
        combo.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
        combo.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        combo.Name = "PrimaryCombo";

        var topRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        topRow.Children.Add(combo);
        topRow.Children.Add(ArchiveUi.Text("", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(8, 0, 0, 0)));
        stack.Children.Add(topRow);

        FillPrimaryCombo(kit, combo);
        var countTb = (TextBlock)topRow.Children[1];
        countTb.Name = "PrimaryCount";
        UpdatePrimaryComboCount(kit, null, countTb);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem item && item.Tag is string name)
            {
                if (_draft.Weapons.GetValueOrDefault("0") == name) return;
                var oldPrim = _draft.Weapons.GetValueOrDefault("0");
                if (!string.IsNullOrWhiteSpace(oldPrim))
                    _specsByWeapon[oldPrim] = _draft.Specs.ToList();
                _draft.Weapons["0"] = name;
                combo.Tag = name;
                // 切到某把枪时立刻套用它的通用外观；没改过的枪才回到默认外观。
                if (!WeaponAppearanceService.TryApplyExisting(name, _draft))
                {
                    _draft.Sight = null;
                    _draft.Skin = null;
                    _draft.PartSkins.Clear();
                }
                _draft.Specs = _specsByWeapon.TryGetValue(name, out var savedSpecs)
                    ? savedSpecs.ToList()
                    : [];
                _specExpanded = false;
                RenderAll();
            }
        };

        BuildPrimaryHero(stack);
        BuildSpecTree(stack);
        BuildSights(stack);
        BuildSkins(stack);
        BuildPartSkins(stack);
        BuildSlotCards(stack, kit);

        card.Child = stack;
        return card;
    }

    private static void FillPrimaryCombo(OfflineKitInfo kit, ComboBox combo, string query = "")
    {
        combo.Items.Clear();
        var q = query.Trim();
        foreach (var w in kit.Weapons.GetValueOrDefault("0") ?? [])
        {
            if (!string.IsNullOrWhiteSpace(q)
                && !w.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !w.Short.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            combo.Items.Add(new ComboBoxItem { Content = w.Label, Tag = w.Name });
        }
        var selected = combo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag as string == (combo.Tag as string));
        if (selected is not null) combo.SelectedItem = selected;
        else if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void UpdatePrimaryComboCount(OfflineKitInfo kit, TextBox? search, TextBlock count)
    {
        var list = kit.Weapons.GetValueOrDefault("0") ?? [];
        var q = ArchiveUi.Matches(search, "") ? "" : (search?.Text ?? "").Trim();
        var filtered = list.Where(w => string.IsNullOrWhiteSpace(q)
            || w.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
            || w.Short.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        count.Text = $"{filtered.Count} / {list.Count} 把";
    }

    private void BuildPrimaryHero(StackPanel stack)
    {
        var w = SelectedPrimary;
        if (w is null) return;
        var box = LoadoutUi.SectionBox("武器档案与六维数值", w.Short, top: 0);
        var body = LoadoutUi.Body(box);

        var hero = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = LoadoutUi.Icon(w.ImageUrl, 190, 60, "暂无剪影");
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(icon, 0);
        hero.Children.Add(icon);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        info.Children.Add(ArchiveUi.Text(w.Label, 14, "TextPrimary", bold: true));
        if (!string.IsNullOrWhiteSpace(w.Desc))
            info.Children.Add(ArchiveUi.Text(w.Desc, 11, "TextSecondary",
                wrap: TextWrapping.Wrap, margin: new Thickness(0, 4, 0, 0)));
        Grid.SetColumn(info, 1);
        hero.Children.Add(info);
        body.Children.Add(hero);

        var eff = OfflineCompanyStateService.PreviewStats(w, _draft.Specs);
        if (eff is not null && w.Stats is not null)
            body.Children.Add(LoadoutUi.StatBars(w.Stats, eff));
        stack.Children.Add(box);
    }

    private void BuildSpecTree(StackPanel stack)
    {
        var w = SelectedPrimary;
        if (w is null || w.SpecTree.Count == 0) return;
        var selectedGuids = new HashSet<string>(
            _draft.Specs.Select(t => t.Split('|')[0].Trim()), StringComparer.OrdinalIgnoreCase);
        var selectedIndices = new HashSet<int>(
            w.SpecTree.Where(n => selectedGuids.Contains(n.UnlockGuid)).Select(n => n.Index));
        var cols = Math.Max(2, w.SpecTree.Max(n => n.Col) + 1);

        // 专长已支持真读写：默认折叠成一行标题，不占位置；展开后勾选每层的专长。
        var card = ArchiveUi.Card(14, 12);
        card.Margin = new Thickness(0, 0, 0, 12);
        var outer = new StackPanel();

        var head = new Grid { Cursor = Cursors.Hand, ToolTip = "点击展开/收起武器专长树。勾选后点「保存」会随主武器一起写入游戏配装存档。" };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        var chevron = ArchiveUi.Text(_specExpanded ? "▾" : "▸", 12.5, "Accent", bold: true,
            margin: new Thickness(0, 0, 6, 0), vertical: VerticalAlignment.Center);
        left.Children.Add(chevron);
        left.Children.Add(ArchiveUi.Text("4 层专长", 12, "TextPrimary", bold: true, vertical: VerticalAlignment.Center));
        Grid.SetColumn(left, 0);
        head.Children.Add(left);

        string FormatHint() => _specExpanded
            ? $"当前勾选 {_draft.Specs.Count} 项 · 保存后写入游戏 · 点击收起"
            : $"当前勾选 {_draft.Specs.Count} 项 · 点击展开专长树";
        var right = ArchiveUi.Text(FormatHint(), 11, "TextSecondary", vertical: VerticalAlignment.Center);
        Grid.SetColumn(right, 1);
        head.Children.Add(right);
        outer.Children.Add(head);

        var body = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = _specExpanded ? Visibility.Visible : Visibility.Collapsed,
        };
        var built = false;
        void EnsureBuilt()
        {
            if (built) return;
            FillSpecTreeBody(body, w, selectedIndices, cols);
            built = true;
        }
        if (_specExpanded) EnsureBuilt();
        outer.Children.Add(body);

        head.MouseLeftButtonUp += (_, _) =>
        {
            _specExpanded = !_specExpanded;
            EnsureBuilt();
            body.Visibility = _specExpanded ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = _specExpanded ? "▾" : "▸";
            right.Text = FormatHint();
        };

        card.Child = outer;
        stack.Children.Add(card);
    }

    private void FillSpecTreeBody(StackPanel body, OfflineWeaponInfo w, HashSet<int> selectedIndices, int cols)
    {
        body.Children.Add(ArchiveUi.Text(
            "每层二选一（会自动带上前置层），点「保存」后随主武器一起写入 loadouts.json；游戏运行时不可保存。",
            10.5, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 0, 0, 6)));

        // 路线列头：固定列位，保证各层模块上下对齐并横向铺满
        var header = LoadoutUi.SpecTierRow(cols, "层级");
        var heads = header.Children.OfType<Grid>().First();
        for (var c = 0; c < cols; c++)
            heads.Children.Add(ArchiveUi.Text($"路线 {c + 1}",
                11, "TextSecondary", bold: true, horizontal: HorizontalAlignment.Center));
        body.Children.Add(header);

        var colByIndex = w.SpecTree.ToDictionary(n => n.Index, n => n.Col);
        foreach (var tier in w.SpecTree.Select(n => n.Tier).Distinct().OrderBy(t => t))
        {
            if (tier > 0)
            {
                var children = w.SpecTree.Where(n => n.Tier == tier)
                    .Select(n => (n.Index, n.Col, (IReadOnlyList<int>)n.Parents)).ToList();
                body.Children.Add(LoadoutUi.SpecConnectors(cols, children, colByIndex, selectedIndices.Contains));
            }
            var row = LoadoutUi.SpecTierRow(cols, $"第 {tier + 1} 层");
            var cells = (Grid)row.Children[1];
            foreach (var node in w.SpecTree.Where(n => n.Tier == tier).OrderBy(n => n.Col))
            {
                var locked = node.Parents.Count > 0 && !node.Parents.Any(selectedIndices.Contains);
                var tile = LoadoutUi.Tile(node.Name, node.Desc, node.ImageUrl,
                    selectedIndices.Contains(node.Index), () => ToggleSpec(node), locked: locked,
                    tileHeight: 96, iconWidth: 68, iconHeight: 30,
                    tooltip: $"{node.Name}：{node.Desc}",
                    wrapSubtitle: true, titleSize: 12, subtitleSize: 10.5, fillWidth: true);
                Grid.SetColumn(tile, Math.Clamp(node.Col, 0, cols - 1));
                cells.Children.Add(tile);
            }
            body.Children.Add(row);
        }
    }

    private void ToggleSpec(OfflineSpecNode target)
    {
        var w = SelectedPrimary;
        if (w is null) return;
        if (string.IsNullOrWhiteSpace(_draft.Weapons.GetValueOrDefault("0")))
            _draft.Weapons["0"] = w.Name;

        var byIndex = w.SpecTree.ToDictionary(n => n.Index);
        var selectedGuids = new HashSet<string>(_draft.Specs.Select(t => t.Split('|')[0].Trim()),
            StringComparer.OrdinalIgnoreCase);
        var selected = new HashSet<int>(w.SpecTree.Where(n => selectedGuids.Contains(n.UnlockGuid)).Select(n => n.Index));

        if (!selected.Add(target.Index))
            selected.Remove(target.Index);
        else
        {
            foreach (var n in w.SpecTree.Where(n => n.Tier == target.Tier)) selected.Remove(n.Index);
            selected.Add(target.Index);
            var cur = target;
            var guard = 0;
            while (cur is not null && cur.Parents.Count > 0 && guard++ < 8)
            {
                if (cur.Parents.Any(selected.Contains)) break;
                var parent = cur.Parents.Select(pi => byIndex.GetValueOrDefault(pi))
                    .Where(p => p is not null)
                    .OrderBy(p => Math.Abs(p!.Col - cur.Col))
                    .FirstOrDefault();
                if (parent is null) break;
                foreach (var n in w.SpecTree.Where(n => n.Tier == parent.Tier)) selected.Remove(n.Index);
                selected.Add(parent.Index);
                cur = parent;
            }
        }
        bool changed;
        do
        {
            changed = false;
            foreach (var idx in selected.ToList())
            {
                var n = byIndex.GetValueOrDefault(idx);
                if (n is not null && n.Parents.Count > 0 && !n.Parents.Any(selected.Contains))
                {
                    selected.Remove(idx);
                    changed = true;
                }
            }
        } while (changed);

        _draft.Specs = w.SpecTree.Where(n => selected.Contains(n.Index))
            .OrderBy(n => n.Tier).Select(n => n.Token).ToList();
        _specsByWeapon[w.Name] = _draft.Specs.ToList();
        RenderAll();
    }

    private void BuildSights(StackPanel stack)
    {
        var w = SelectedPrimary;
        if (w is null) return;
        var choices = WeaponSightCatalogService.GetChoices(w);
        var opticCount = choices.Count(c => !c.IsMechanical);
        var mechCount = choices.Count(c => c.IsMechanical);

        var box = LoadoutUi.SectionBox("瞄具 / 准星（与游戏内同一选择）",
            $"{w.Label} · 倍镜 {opticCount} 款 · 机瞄 {mechCount} 款", top: 0);
        var body = LoadoutUi.Body(box);

        var filterRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        filterRow.Children.Add(LoadoutUi.Seg($"全部（{choices.Count}）", _sightFilter == "all", () => { _sightFilter = "all"; RenderAll(); }));
        filterRow.Children.Add(LoadoutUi.Seg($"倍镜（{opticCount}）", _sightFilter == "optic", () => { _sightFilter = "optic"; RenderAll(); }));
        filterRow.Children.Add(LoadoutUi.Seg($"机瞄（{mechCount}）", _sightFilter == "mech", () => { _sightFilter = "mech"; RenderAll(); }));
        body.Children.Add(filterRow);

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in choices)
        {
            if (_sightFilter == "optic" && c.IsMechanical) continue;
            if (_sightFilter == "mech" && !c.IsMechanical) continue;
            wrap.Children.Add(BuildSightChoiceTile(c, w));
        }
        body.Children.Add(wrap);
        stack.Children.Add(box);
    }

    private Border BuildSightChoiceTile(WeaponSightChoice choice, OfflineWeaponInfo w)
    {
        var paintIcon = OfflineCompanyStateService.LoadSkinIconByRel(choice.IconSkinRel);
        var sel = string.Equals(_draft.Sight, choice.Rel, StringComparison.OrdinalIgnoreCase);
        return BuildSightCard(paintIcon, choice.Name, choice.Subtitle,
            LoadReticleThumbByPath(choice.ReticleSvgPath), sel, () =>
        {
            if (string.IsNullOrWhiteSpace(_draft.Weapons.GetValueOrDefault("0")))
                _draft.Weapons["0"] = w.Name;
            _draft.Sight = choice.Rel;
            _draft.PartSkins.Remove("frontsight");
            RenderAll();
        }, choice.Tooltip);
    }

    private static System.Windows.Media.ImageSource? LoadReticleThumbByPath(string path) =>
        string.IsNullOrWhiteSpace(path) ? null : SvgIconService.Load(path, "#FFFFFF");

    private static Border BuildSightCard(
        System.Windows.Media.ImageSource? paintIcon, string title, string subtitle,
        System.Windows.Media.ImageSource? reticleIcon,
        bool selected, Action onClick, string tooltip)
    {
        var border = new Border
        {
            Width = 232,
            Height = 62,
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(8, 5, 8, 5),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
        };
        border.SetResourceReference(Border.BackgroundProperty, selected ? "AccentSoft" : "CardBg");
        border.SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "CardBorder");
        border.BorderThickness = new Thickness(selected ? 1.4 : 1);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

        // 左：涂装徽章
        var iconBox = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
        };
        if (paintIcon is not null)
        {
            iconBox.Child = new Image
            {
                Source = paintIcon,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        Grid.SetColumn(iconBox, 0);
        grid.Children.Add(iconBox);

        // 中：准星/瞄具名称 + 涂装说明
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 4, 0),
        };
        var t = ArchiveUi.Text(title, 12, selected ? "Accent" : "TextPrimary", bold: selected);
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        textStack.Children.Add(t);
        var st = ArchiveUi.Text(subtitle, 10, "TextSecondary", margin: new Thickness(0, 3, 0, 0));
        st.TextTrimming = TextTrimming.CharacterEllipsis;
        textStack.Children.Add(st);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        // 右：黑白瞄具轮廓缩略图（白线条 + 深底，和游戏内一致）
        var reticleBox = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1C, 0x20, 0x27)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (reticleIcon is not null)
        {
            reticleBox.Child = new Image
            {
                Source = reticleIcon,
                Stretch = Stretch.Uniform,
                Width = 36,
                Height = 36,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        Grid.SetColumn(reticleBox, 2);
        grid.Children.Add(reticleBox);

        border.Child = grid;
        border.MouseLeftButtonUp += (_, _) => onClick();
        border.MouseEnter += (_, _) => { if (!selected) border.SetResourceReference(Border.BorderBrushProperty, "Accent"); };
        border.MouseLeave += (_, _) => { if (!selected) border.SetResourceReference(Border.BorderBrushProperty, "CardBorder"); };
        return border;
    }

    private void BuildSkins(StackPanel stack)
    {
        var w = SelectedPrimary;
        if (w is null) return;
        var box = LoadoutUi.SectionBox("整枪涂装（官方材质预览）", null, top: 0);
        var body = LoadoutUi.Body(box);
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        body.Children.Add(wrap);
        FillSkinGrid(w, wrap, null);
        stack.Children.Add(box);
    }

    private void FillSkinGrid(OfflineWeaponInfo w, WrapPanel wrap, TextBox? search)
    {
        wrap.Children.Clear();
        wrap.Children.Add(LoadoutUi.Tile("默认原皮", "", null,
            string.IsNullOrWhiteSpace(_draft.Skin), () => { _draft.Skin = null; RenderAll(); },
            tileWidth: 112, tileHeight: 78, iconWidth: 74, iconHeight: 32, tooltip: "默认涂装"));
        var q = (search?.Text ?? "").Trim();
        var skins = w.Skins.Where(s => string.IsNullOrWhiteSpace(q)
            || s.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
            || s.Key.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var s in skins)
        {
            var tooltip = $"{s.Label} ({s.Key})"
                + (OfflineCompanyStateService.HasNoNativeIcon(s.Key)
                    ? " · 特殊变体键，游戏档案中无独立图标"
                    : string.Empty);
            wrap.Children.Add(LoadoutUi.Tile(s.Label, s.Key, s.ImageUrl, _draft.Skin == s.Key, () =>
            {
                if (string.IsNullOrWhiteSpace(_draft.Weapons.GetValueOrDefault("0")))
                    _draft.Weapons["0"] = w.Name;
                _draft.Skin = s.Key;
                RenderAll();
            }, tileWidth: 112, tileHeight: 78, iconWidth: 74, iconHeight: 32,
               tooltip: tooltip, skinKey: s.Key));
        }
    }

    private void BuildPartSkins(StackPanel stack)
    {
        var w = SelectedPrimary;
        if (w is null || w.PartSlots.Count == 0) return;
        // 准星外观已挪到上方「瞄具 / 准星」统一选择（写 loadouts.json 的 sights 槽），不再在分部位重复显示。
        var slots = w.PartSlots.Where(s => !s.Slot.Equals("frontsight", StringComparison.OrdinalIgnoreCase)).ToList();
        if (slots.Count == 0) return;
        var activeCount = slots.Count(s => _draft.PartSkins.ContainsKey(s.Slot));
        var box = LoadoutUi.SectionBox("分部位自由混搭（机匣 / 枪托 / 护手 / 枪管 / 弹匣 / 枪口）",
            $"已混搭 {activeCount} 个部位", top: 0);
        var body = LoadoutUi.Body(box);
        var expander = new Expander
        {
            Header = activeCount > 0 ? "展开调整各部位涂装" : "点击展开",
            IsExpanded = activeCount > 0,
        };
        expander.SetResourceReference(ForegroundProperty, "TextPrimary");
        var grid = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var slot in slots)
        {
            var item = new StackPanel { Margin = new Thickness(0, 0, 14, 8) };
            item.Children.Add(ArchiveUi.Text(slot.LabelZh, 10.5, "TextSecondary"));
            var combo = new ComboBox { Width = 200, Height = 30, Margin = new Thickness(0, 4, 0, 0), FontSize = 11.5 };
            combo.SetResourceReference(Control.BackgroundProperty, "CardBg");
            combo.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
            combo.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            combo.Items.Add(new ComboBoxItem { Content = "（跟随整枪涂装）", Tag = "" });
            foreach (var opt in slot.Options)
                combo.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt.Rel });
            var cur = combo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => i.Tag as string == _draft.PartSkins.GetValueOrDefault(slot.Slot));
            combo.SelectedItem = cur ?? combo.Items[0];
            var slotName = slot.Slot;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is not ComboBoxItem ci) return;
                if (string.IsNullOrWhiteSpace(ci.Tag as string)) _draft.PartSkins.Remove(slotName);
                else _draft.PartSkins[slotName] = ci.Tag.ToString()!;
                RenderAll();
            };
            item.Children.Add(combo);
            grid.Children.Add(item);
        }
        expander.Content = grid;
        body.Children.Add(expander);
        stack.Children.Add(box);
    }

    private void BuildSlotCards(StackPanel stack, OfflineKitInfo kit)
    {
        var box = LoadoutUi.SectionBox("副武器 · 近战武器 · 配备 · 手雷", top: 0);
        var body = LoadoutUi.Body(box);
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var slotKey in kit.Weapons.Keys.Where(k => k != "0" && GameLoadoutWriter.BflSlotToTongaSlot.ContainsKey(k))
                     .OrderBy(k => GameLoadoutWriter.BflSlotToTongaSlot[k]))
        {
            var slotName = _state?.WeaponSlotZh.GetValueOrDefault(slotKey) ?? ("槽位 " + slotKey);
            var options = kit.Weapons[slotKey];
            var item = new StackPanel { Width = 215, Margin = new Thickness(0, 0, 12, 8) };
            item.Children.Add(ArchiveUi.Text(slotName, 10.5, "TextSecondary", bold: true));
            var combo = new ComboBox { Height = 30, Margin = new Thickness(0, 4, 0, 0), FontSize = 11.5 };
            combo.SetResourceReference(Control.BackgroundProperty, "CardBg");
            combo.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
            combo.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            combo.Items.Add(new ComboBoxItem { Content = "（未装备）", Tag = "" });
            foreach (var opt in options)
                combo.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt.Name });
            var cur = combo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => i.Tag as string == _draft.Weapons.GetValueOrDefault(slotKey));
            combo.SelectedItem = cur ?? combo.Items[0];
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is not ComboBoxItem ci) return;
                if (string.IsNullOrWhiteSpace(ci.Tag as string))
                {
                    _draft.Weapons.Remove(slotKey);
                    _clearedSlots.Add(slotKey);
                }
                else
                {
                    _draft.Weapons[slotKey] = ci.Tag.ToString()!;
                    _clearedSlots.Remove(slotKey);
                }
                CacheSessionDraft();
                UpdateActionSummary();
            };
            item.Children.Add(combo);
            wrap.Children.Add(item);
        }
        body.Children.Add(wrap);
        stack.Children.Add(box);
    }

    private Border BuildRightPanel(OfflineKitInfo kit)
    {
        var card = ArchiveUi.Card(14, 0);
        var stack = new StackPanel();
        ArchiveUi.SubHeader(stack, "士兵角色 · 精英英雄",
            ArchiveUi.Text($"{kit.Characters.Count} 名可用", 11, "TextSecondary"));

        var charWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var ch in kit.Characters)
        {
            charWrap.Children.Add(LoadoutUi.Tile(ch.Label, ch.IsElite ? "精英英雄" : "士兵",
                null, _draft.Char == ch.Id, () =>
                {
                    _draft.Char = ch.Id;
                    RenderAll();
                }, tileWidth: 112, tileHeight: 46, titleSize: 10.5, subtitleSize: 9,
                tooltip: $"{ch.Label} · {(ch.IsElite ? "精英英雄" : "士兵")}"));
        }
        stack.Children.Add(charWrap);
        stack.Children.Add(ArchiveUi.Text("保存后随下次部署出生生效（需先关闭游戏再保存）", 11, "TextSecondary",
            margin: new Thickness(4, 8, 0, 0)));

        card.Child = stack;
        return card;
    }

    private void RenderActionBar()
    {
        var bar = ArchiveUi.Card(12, 12);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var summary = ArchiveUi.Text("", 11.5, "TextSecondary", vertical: VerticalAlignment.Center,
            wrap: TextWrapping.Wrap);
        summary.Name = "InfantrySummary";
        Grid.SetColumn(summary, 0);
        grid.Children.Add(summary);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btns.Children.Add(LoadoutUi.ActionButton("保存", true, () =>
        {
            if (string.IsNullOrWhiteSpace(_kitKey)) return;
            if (string.IsNullOrWhiteSpace(_dataDir))
            {
                MessageBox.Show("未找到游戏插件数据目录，当前只能浏览档案，无法保存。\n请确认游戏目录与 Tonga-Loadout 插件已部署。",
                    "无法保存", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var curPrim = _draft.Weapons.GetValueOrDefault("0");
            if (!string.IsNullOrWhiteSpace(curPrim))
                _specsByWeapon[curPrim] = _draft.Specs.ToList();
            var draftToSave = _draft.Clone();
            if (!string.IsNullOrWhiteSpace(curPrim) && _specsByWeapon.TryGetValue(curPrim, out var primSpecs))
                draftToSave.Specs = primSpecs.ToList();
            // 先更新这把枪的通用外观，其它国家/兵种再选这把枪时立即显示。
            WeaponAppearanceService.SaveFromDraft(draftToSave.Weapons.GetValueOrDefault("0"), draftToSave);
            var gameWrite = GameLoadoutWriter.WriteKitLoadout(
                _kitKey, draftToSave, CurrentKit, SelectedPrimary, clearedSlotKeys: _clearedSlots);
            // 已写盘的槽位移除内存草稿标记；下次切换时读到的就是刚保存的内容。
            SessionDrafts.Remove(SessionKey(_kitKey));
            if (_mirrorAllKits)
            {
                foreach (var k in SessionDrafts.Keys.Where(k => k.StartsWith(_playerName + "|", StringComparison.Ordinal)).ToList())
                    SessionDrafts.Remove(k);
            }
            else if (_syncDualRole && _state is not null)
            {
                foreach (var other in _state.Kits.Where(k => k.Key != _kitKey
                             && k.Meta.Faction == CurrentKit?.Meta.Faction && k.Meta.Class == CurrentKit?.Meta.Class))
                    SessionDrafts.Remove(SessionKey(other.Key));
            }
            LoadDraft();
            RenderAll();
            var message = "";
            if (!string.IsNullOrWhiteSpace(draftToSave.Weapons.GetValueOrDefault("0")))
                message += "这把枪的皮肤与瞄具已存为通用外观：其它国家/兵种选上这把枪都会自动显示。\n\n";
            if (gameWrite.Written)
            {
                message += $"游戏配装存档已写入（{gameWrite.Applied.Count} 项：{string.Join("、", gameWrite.Applied)}）。";
                if (gameWrite.SkippedReasons.Count > 0)
                    message += "\n注意：" + string.Join("\n", gameWrite.SkippedReasons);
                message += "\n\n下次启动游戏进对局部署即可生效。";
            }
            else
            {
                message += "游戏配装存档未写入：\n" + string.Join("\n", gameWrite.SkippedReasons);
            }
            MessageBox.Show(message, gameWrite.Written ? "保存成功" : "未写入存档",
                MessageBoxButton.OK, gameWrite.Written ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }));
        Grid.SetColumn(btns, 1);
        grid.Children.Add(btns);
        bar.Child = grid;
        Root.Children.Add(bar);
        UpdateActionSummary();
    }

    private void UpdateActionSummary()
    {
        var tb = FindVisualChild<TextBlock>(Root, "InfantrySummary");
        if (tb is null) return;
        var parts = new List<string> { CurrentKit?.Meta.Label ?? _kitKey };
        if (_draft.Weapons.Count > 0) parts.Add($"装备 {_draft.Weapons.Count} 槽");
        if (_draft.Sight is not null) parts.Add("自定义瞄具");
        if (_draft.Skin is not null) parts.Add("涂装");
        if (_draft.PartSkins.Count > 0) parts.Add($"分部位 {_draft.PartSkins.Count}");
        if (_draft.Specs.Count > 0) parts.Add($"专长 {_draft.Specs.Count} 项");
        if (_draft.Char.HasValue) parts.Add("已选角色");
        if (_gameOverlay is { HasRecord: true } && !IsDirty)
        {
            parts.Add("来源：游戏内配装");
            if (_gameOverlay.TalentCount > 0) parts.Add($"游戏专长 {_gameOverlay.TalentCount} 项");
        }
        if (OfflineCompanyStateService.LastLoadDegraded) parts.Add("缓存浏览（只读）");
        tb.Text = parts.Count > 1 ? string.Join("  |  ", parts) : "准备就绪";
    }

    private static T? FindVisualChild<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T fe && fe.Name == name) return fe;
            var found = FindVisualChild<T>(child, name);
            if (found is not null) return found;
        }
        return null;
    }
}
