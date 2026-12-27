using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>
/// 战地 5「步兵档案」：原生复刻离线连队工作台的配装编辑与热重载。
/// 目录只读探测本机工作台；编辑结果经 LoadoutPresetService 原子写 preset.txt（不写强制热注入触发文件），
/// Tonga 插件轮询到变化后自动重载；同时监测游戏内改动并回读，写前自动备份，可一键回退。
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
    private bool _mirrorAllKits;
    private bool _initialized;
    private string _fileSnapshot = "";
    private string _displaySnapshot = "";
    private GameKitOverlayInfo? _gameOverlay;
    private string _lastConflictSignature = "";
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    // 本次 BFL 运行期间的内存草稿（不落盘）：切阵营/兵种再切回来仍保留改动；退出 BFL 未保存即作废。
    private static readonly Dictionary<string, OfflineKitPreset> SessionDrafts = new(StringComparer.Ordinal);
    private string SessionKey(string kitKey) => _playerName + "|" + kitKey;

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
        var baseState = OfflineCompanyStateService.LoadForArchive();
        if (baseState is null) { RenderUnavailable(); return; }
        // 只列游戏服务器当前地图/阵营真实加载的兵种（company_catalog.json），不再列不会出生到你身上的幽灵兵种。
        _state = RuntimeKitCatalogService.BuildRuntimeState(_dataDir, baseState);

        var liveKey = _state.Status.Kit;
        var liveKit = _state.Kits.FirstOrDefault(k => k.Key == liveKey);
        if (string.IsNullOrWhiteSpace(_kitKey) || _state.Kits.All(k => k.Key != _kitKey))
        {
            var pick = _state.Kits.FirstOrDefault(k => k.Meta.Faction == _faction && k.Meta.Class == _class && k.Meta.IsRole2 == _role2)
                       ?? liveKit ?? _state.Kits.FirstOrDefault();
            _kitKey = pick?.Key ?? "";
        }
        var curKit = _state.Kits.FirstOrDefault(k => k.Key == _kitKey) ?? _state.Kits.FirstOrDefault();
        if (curKit is not null)
        {
            _faction = curKit.Meta.Faction;
            _class = curKit.Meta.Class;
            _role2 = curKit.Meta.IsRole2;
        }

        LoadDraft();
        _lastConflictSignature = "";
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

    private TextBlock? _liveStatusTb;

    private void UpdateLiveStatusLabel()
    {
        if (_liveStatusTb is null) return;
        var liveKey = RuntimeKitCatalogService.ReadLiveKitKey(_dataDir);
        if (string.IsNullOrWhiteSpace(liveKey))
        {
            _liveStatusTb.Text = "暂未读到游戏内实时兵种（开局部署后自动显示）";
            return;
        }
        var lk = _state?.Kits.FirstOrDefault(k => k.Key.Equals(liveKey, StringComparison.OrdinalIgnoreCase));
        var label = lk is not null ? $"{lk.Meta.Label}（{lk.Key}）" : liveKey;
        _liveStatusTb.Text = label + (liveKey.Equals(_kitKey, StringComparison.OrdinalIgnoreCase)
            ? "  ·  与当前编辑兵种一致"
            : "  ·  注意：与正在编辑的兵种不同，出生看的是当前游戏兵种");
    }

    private void CheckExternalChange()
    {
        UpdateLiveStatusLabel();
        if (!_initialized || _state is null || string.IsNullOrWhiteSpace(_dataDir)) return;
        var disk = ReadKitSnapshot(_dataDir, _playerName, _kitKey);
        if (string.Equals(disk, _fileSnapshot, StringComparison.Ordinal)) return;
        if (!IsDirty)
        {
            LoadDraft();
            _lastConflictSignature = "";
            RenderAll();
            return;
        }
        if (disk == _lastConflictSignature) return;
        _lastConflictSignature = disk;
        var adopt = MessageBox.Show(
            "检测到游戏内（!gun 指令）修改了当前兵种配置，而 BFL 中也有未保存的改动。\n\n"
            + "是 = 采用游戏内最新配置，放弃 BFL 草稿；\n"
            + "否 = 保留 BFL 草稿（保存时会覆盖游戏内该兵种）。",
            "配装冲突", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (adopt == MessageBoxResult.Yes)
        {
            SessionDrafts.Remove(SessionKey(_kitKey));
            LoadDraft();
            RenderAll();
        }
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
        if (SessionDrafts.TryGetValue(SessionKey(_kitKey), out var sessionDraft))
            _draft = sessionDraft.Clone();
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
            "当前玩家 " + _playerName + " · 只列本张地图真实加载的兵种（1 队 / 2 队） · 保存自动备份并热重载 · 枪皮肤与瞄具按枪全局通用"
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

        row1.Children.Add(ArchiveUi.Text("队伍", 11, "TextSecondary",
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

        // 实时提示游戏当前兵种（插件每 2.5 秒刷新 status.txt），避免改了 A 兵种却出生在 B 兵种上。
        var liveRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        liveRow.Children.Add(ArchiveUi.Text("当前游戏兵种：", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 6, 0)));
        _liveStatusTb = ArchiveUi.Text("", 11.5, "TextPrimary", vertical: VerticalAlignment.Center, bold: true);
        liveRow.Children.Add(_liveStatusTb);
        var liveKitNow = RuntimeKitCatalogService.ReadLiveKitKey(_dataDir);
        if (!string.IsNullOrWhiteSpace(liveKitNow))
        {
            liveRow.Children.Add(LoadoutUi.Seg("跳到此兵种", false, () =>
            {
                var lkKey = RuntimeKitCatalogService.ReadLiveKitKey(_dataDir) ?? liveKitNow;
                var lk = _state.Kits.FirstOrDefault(k => k.Key.Equals(lkKey, StringComparison.OrdinalIgnoreCase));
                if (lk is null)
                {
                    MessageBox.Show("游戏当前兵种 " + lkKey + " 不在当前兵种目录中（可能刚换地图，请稍等目录刷新）。",
                        "未找到兵种", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                _faction = lk.Meta.Faction;
                _class = lk.Meta.Class;
                _role2 = lk.Meta.IsRole2;
                SelectKit();
            }));
        }
        UpdateLiveStatusLabel();
        stack.Children.Add(liveRow);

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
            ArchiveUi.Text($"{kit.Meta.Label} · {kit.Key}", 11, "TextSecondary"));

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
                _draft.Weapons["0"] = name;
                combo.Tag = name;
                // 切到某把枪时立刻套用它的通用外观；没改过的枪才回到默认外观。
                if (!WeaponAppearanceService.TryApplyExisting(name, _draft))
                {
                    _draft.Sight = null;
                    _draft.Skin = null;
                    _draft.PartSkins.Clear();
                }
                _draft.Specs.Clear();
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
        var box = LoadoutUi.SectionBox("4 层专长", $"已选 {selectedIndices.Count} / 4 层", top: 0);
        var body = LoadoutUi.Body(box);
        if (_gameOverlay is { HasRecord: true, TalentCount: > 0 })
        {
            body.Children.Add(ArchiveUi.Text(
                $"游戏内已保存 {_gameOverlay.TalentCount} 项专长（游戏只记录 GUID，本地无法对应到具体专长名称；以下勾选来自 BFL 预设，本条会随保存写入 preset.txt）",
                10.5, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 0, 0, 6)));
        }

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
        stack.Children.Add(box);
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
        RenderAll();
    }

    private void BuildSights(StackPanel stack)
    {
        var w = SelectedPrimary;
        if (w is null) return;
        var box = LoadoutUi.SectionBox("瞄具 / 倍镜（含官方分划预览）", $"{w.Label} · {w.Sights.Count} 款", top: 0);
        var body = LoadoutUi.Body(box);
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        wrap.Children.Add(LoadoutUi.Tile("默认原厂瞄具", "跟随武器默认", null,
            string.IsNullOrWhiteSpace(_draft.Sight), () => { _draft.Sight = null; RenderAll(); },
            tileWidth: 128, tileHeight: 78, tooltip: "默认原厂瞄具"));
        foreach (var s in w.Sights)
        {
            var sel = _draft.Sight == s.Rel;
            wrap.Children.Add(LoadoutUi.Tile(s.Name, s.Loaded ? s.Zoom : s.Zoom + " · 未加载",
                s.ReticleUrl, sel, () =>
                {
                    if (string.IsNullOrWhiteSpace(_draft.Weapons.GetValueOrDefault("0")))
                        _draft.Weapons["0"] = w.Name;
                    _draft.Sight = s.Rel;
                    RenderAll();
                }, locked: !s.Loaded, tileWidth: 128, tileHeight: 78, iconWidth: 46, iconHeight: 34,
                tooltip: s.Desc));
        }
        body.Children.Add(wrap);
        stack.Children.Add(box);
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
            string.IsNullOrWhiteSpace(_draft.Skin), () => { _draft.Skin = null; _draft.PartSkins.Clear(); RenderAll(); },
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
                // 选整枪皮肤时清掉之前的分部位覆盖，避免旧皮肤的瞄具环/机匣等零件叠在新皮肤上。
                _draft.Skin = s.Key;
                _draft.PartSkins.Clear();
                RenderAll();
            }, tileWidth: 112, tileHeight: 78, iconWidth: 74, iconHeight: 32,
               tooltip: tooltip, skinKey: s.Key));
        }
    }

    private void BuildPartSkins(StackPanel stack)
    {
        var w = SelectedPrimary;
        if (w is null || w.PartSlots.Count == 0) return;
        var box = LoadoutUi.SectionBox("分部位自由混搭（机匣 / 枪托 / 护手 / 枪管 / 弹匣 / 枪口 / 准星）",
            $"已混搭 {_draft.PartSkins.Count} 个部位", top: 0);
        var body = LoadoutUi.Body(box);
        var expander = new Expander
        {
            Header = _draft.PartSkins.Count > 0 ? "展开调整各部位涂装" : "点击展开",
            IsExpanded = _draft.PartSkins.Count > 0,
        };
        expander.SetResourceReference(ForegroundProperty, "TextPrimary");
        var grid = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var slot in w.PartSlots)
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
        foreach (var slotKey in kit.Weapons.Keys.Where(k => k != "0").OrderBy(k => int.TryParse(k, out var n) ? n : 99))
        {
            var slotName = _state?.WeaponSlotZh.GetValueOrDefault(slotKey) ?? ("槽位 " + slotKey);
            var options = kit.Weapons[slotKey];
            var item = new StackPanel { Width = 215, Margin = new Thickness(0, 0, 12, 8) };
            item.Children.Add(ArchiveUi.Text($"{slotKey} · {slotName}", 10.5, "TextSecondary", bold: true));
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
                if (string.IsNullOrWhiteSpace(ci.Tag as string)) _draft.Weapons.Remove(slotKey);
                else _draft.Weapons[slotKey] = ci.Tag.ToString()!;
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
        ArchiveUi.SubHeader(stack, "士兵角色 · 精英英雄 · 衣物换装",
            ArchiveUi.Text($"{kit.Characters.Count} 名可用", 11, "TextSecondary"));

        var charWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var ch in kit.Characters)
        {
            charWrap.Children.Add(LoadoutUi.Tile(ch.Label, ch.IsElite ? "精英英雄" : "士兵",
                ch.ImageUrl, _draft.Char == ch.Id, () =>
                {
                    _draft.Char = ch.Id;
                    _draft.Outfits.Clear();
                    RenderAll();
                }, tileWidth: 132, tileHeight: 82, iconWidth: 70, iconHeight: 32,
                tooltip: $"{ch.Label} · {(ch.IsElite ? "精英英雄" : "士兵")}"));
        }
        stack.Children.Add(charWrap);

        var charRef = kit.Characters.FirstOrDefault(c => c.Id == _draft.Char);
        var slotData = charRef is null ? null : _state?.Characters.GetValueOrDefault(charRef.Name);
        if (slotData is not null && slotData.Slots.Count > 0)
        {
            var outBox = LoadoutUi.SectionBox("衣物换装（下次部署出生生效）", charRef!.Label, top: 4);
            var outBody = LoadoutUi.Body(outBox);
            foreach (var slot in slotData.Slots)
            {
                outBody.Children.Add(ArchiveUi.Text(slot.LabelZh, 11, "TextSecondary", bold: true,
                    margin: new Thickness(0, 2, 0, 4)));
                var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (var it in slot.Items)
                {
                    var sel = _draft.Outfits.GetValueOrDefault(slot.Slot.ToString()) == it.Id;
                    wrap.Children.Add(LoadoutUi.Tile(it.Label, it.Rarity, it.ImageUrl ?? it.BgImageUrl,
                        sel, () =>
                        {
                            _draft.Outfits[slot.Slot.ToString()] = it.Id;
                            RenderAll();
                        }, tileWidth: 118, tileHeight: 78, iconWidth: 58, iconHeight: 30));
                }
                outBody.Children.Add(wrap);
            }
            stack.Children.Add(outBox);
        }
        else
        {
            ArchiveUi.AddEmpty(stack, "未选择士兵角色", "选择上方士兵或精英英雄后，可在此单独搭配各部位衣物。");
        }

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
            if (GameLoadoutWriter.IsGameRunning())
            {
                var runChoice = MessageBox.Show(
                    "检测到游戏正在运行。\n\n游戏开着时只能更新「实战插件预设」，写不进「部署菜单读取的游戏配装存档」，会出现「部署界面没皮肤、进实战才有皮肤」的两边不一致。\n\n点「否」＝先取消保存，你去关闭游戏后再点一次保存（推荐，内存里的改动会保留）。\n点「是」＝仍要现在只保存实战插件预设（部署界面暂不同步）。",
                    "游戏正在运行", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (runChoice != MessageBoxResult.Yes) return;
            }
            var disk = ReadKitSnapshot(_dataDir, _playerName, _kitKey);
            if (!string.Equals(disk, _fileSnapshot, StringComparison.Ordinal))
            {
                var adopt = MessageBox.Show(
                    "游戏内已修改当前兵种配置。\n\n是 = 采用游戏内最新配置；\n否 = 用 BFL 当前草稿覆盖并保存。",
                    "配装冲突", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (adopt == MessageBoxResult.Yes)
                {
                    SessionDrafts.Remove(SessionKey(_kitKey));
                    LoadDraft();
                    _lastConflictSignature = "";
                    RenderAll();
                    return;
                }
            }
            var allKeys = _state?.Kits.Select(k => k.Key).ToList() ?? [];
            var draftToSave = _draft.Clone();
            // 保存前清理不属于当前枪的残留部位与专长，避免旧预设零件叠加成花皮/双瞄具。
            if (SelectedPrimary is { } wp)
            {
                var validPartSlots = new HashSet<string>(wp.PartSlots.Select(ps => ps.Slot), StringComparer.OrdinalIgnoreCase);
                foreach (var pk in draftToSave.PartSkins.Keys.ToList())
                    if (!validPartSlots.Contains(pk)) draftToSave.PartSkins.Remove(pk);
                if (wp.SpecTree.Count > 0)
                {
                    var validSpecs = new HashSet<string>(wp.SpecTree.Select(n => n.Token), StringComparer.OrdinalIgnoreCase);
                    draftToSave.Specs = draftToSave.Specs.Where(s => validSpecs.Contains(s)).ToList();
                }
            }
            _draft = draftToSave.Clone();
            // 先更新这把枪的通用外观，其它国家/兵种再选这把枪时立即显示。
            WeaponAppearanceService.SaveFromDraft(draftToSave.Weapons.GetValueOrDefault("0"), draftToSave);
            var targets = LoadoutPresetService.SaveKit(_dataDir, _playerName, _kitKey, draftToSave,
                _syncDualRole, allKeys, _mirrorAllKits, _state?.Kits);
            var gameWrite = GameLoadoutWriter.WritePrimaryLoadout(
                _kitKey, draftToSave, CurrentKit, SelectedPrimary);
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
            _lastConflictSignature = "";
            RenderAll();
            var targetLabels = targets.Select(t =>
                _state?.Kits.FirstOrDefault(k => k.Key.Equals(t, StringComparison.OrdinalIgnoreCase))?.Meta.Label ?? t).ToList();
            var message = $"已保存至 {targets.Count} 个真实兵种：{string.Join("、", targetLabels)}（插件预设已备份）。";
            if (!string.IsNullOrWhiteSpace(draftToSave.Weapons.GetValueOrDefault("0")))
                message += "\n这把枪的皮肤与瞄具已存为通用外观：其它兵种选上这把枪都会自动显示。\n";
            message += "\n";
            if (gameWrite.Written)
            {
                message += $"游戏配装存档已同步写入（{string.Join("、", gameWrite.Applied)}）。";
                if (gameWrite.SkippedReasons.Count > 0)
                    message += "\n提示：" + string.Join("\n", gameWrite.SkippedReasons);
                message += "\n\n下次部署出生时生效；请确认你部署的队伍/兵种与上面写入的兵种一致。";
            }
            else
            {
                message += "游戏配装存档（loadouts.json）本次未写入：\n" + string.Join("\n", gameWrite.SkippedReasons)
                    + "\n注意：部署菜单里「替换主武器」列表读的是 loadouts.json；若它与手里不一致，请退出游戏后在 BFL 再点一次保存。";
            }
            MessageBox.Show(message, gameWrite.Written ? "保存成功" : "已保存插件预设（游戏存档未写入）",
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
        if (_draft.Outfits.Count > 0) parts.Add($"衣物 {_draft.Outfits.Count} 件");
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
