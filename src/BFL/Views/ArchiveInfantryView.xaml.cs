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
    private string _weaponSearch = "";
    private string _skinSearch = "";
    private string _charSearch = "";
    private bool _initialized;
    private string _fileSnapshot = "";
    private string _lastConflictSignature = "";
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    public ArchiveInfantryView()
    {
        InitializeComponent();
        _initialized = true;
        _watchTimer.Tick += (_, _) => CheckExternalChange();
        Loaded += (_, _) => _watchTimer.Start();
        Unloaded += (_, _) => _watchTimer.Stop();
    }

    public void Bind(GameProfile profile, string playerName, Bf5ArchiveSnapshot? snapshot)
    {
        _profile = profile;
        _playerName = playerName;
        _dataDir = snapshot?.DataDirectory ?? Bf5ArchiveService.ResolveDataDirectory(profile) ?? "";
        _state = OfflineCompanyStateService.Load();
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
        _lastConflictSignature = "";
        RenderAll();
    }

    private bool IsDirty => string.Equals(LoadoutPresetService.SerializePreset(_draft), _fileSnapshot, StringComparison.Ordinal) == false;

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
        if (string.IsNullOrWhiteSpace(_kitKey)) return;
        var (kits, _) = LoadoutPresetService.Read(_dataDir);
        var saved = kits.GetValueOrDefault(_playerName)?.GetValueOrDefault(_kitKey);
        if (saved is not null)
        {
            _draft = saved.Clone();
            _fileSnapshot = LoadoutPresetService.SerializePreset(saved);
        }
    }

    private void RenderUnavailable()
    {
        Root.Children.Clear();
        ArchiveUi.AddTitle(Root, "步兵连队 · 配装编辑", "本机离线连队目录只读探测");
        ArchiveUi.AddEmpty(Root, "未连接到离线连队工作台", OfflineCompanyStateService.DescribeUnavailable());
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(LoadoutUi.ActionButton("重新连接", true, () => Bind(_profile, _playerName, null)));
        Root.Children.Add(row);
    }

    private void RenderAll()
    {
        if (!_initialized || _state is null) return;
        Root.Children.Clear();
        ArchiveUi.AddTitle(Root, "步兵连队 · 配装编辑",
            "当前玩家 " + _playerName + " · 保存写入 preset.txt，游戏自动热重载（写前自动备份）");

        RenderFilterBar();
        var kit = CurrentKit;
        if (kit is null)
        {
            ArchiveUi.AddEmpty(Root, "未找到可用兵种", "离线连队目录中没有兵种槽位数据。");
            return;
        }

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var maxH = Math.Max(300, (Window.GetWindow(this)?.ActualHeight ?? 1000) - 620);
        var left = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = maxH,
            Content = BuildLeftPanel(kit) };
        var right = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = maxH,
            Content = BuildRightPanel(kit) };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        Root.Children.Add(grid);

        RenderActionBar();
    }

    private void RenderFilterBar()
    {
        if (_state is null) return;
        var bar = ArchiveUi.Card(12, 12);
        var stack = new StackPanel();
        var row1 = new WrapPanel { Orientation = Orientation.Horizontal };

        row1.Children.Add(ArchiveUi.Text("阵营", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 8, 0)));
        foreach (var fac in _state.Kits.Select(k => (k.Meta.Faction, k.Meta.FactionZh)).Distinct())
            row1.Children.Add(LoadoutUi.Seg(fac.FactionZh, fac.Faction == _faction, () =>
            {
                _faction = fac.Faction;
                _class = _state.Kits.First(k => k.Meta.Faction == _faction).Meta.Class;
                _role2 = false;
                SelectKit();
            }));

        row1.Children.Add(ArchiveUi.Text("兵种", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(14, 0, 8, 0)));
        foreach (var cls in _state.Kits.Where(k => k.Meta.Faction == _faction)
                     .Select(k => (k.Meta.Class, k.Meta.ClassZh)).Distinct())
            row1.Children.Add(LoadoutUi.Seg(cls.ClassZh, cls.Class == _class, () =>
            {
                _class = cls.Class;
                _role2 = false;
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
        _kitKey = kit.Key;
        _faction = kit.Meta.Faction;
        _class = kit.Meta.Class;
        _role2 = kit.Meta.IsRole2;
        LoadDraft();
        RenderAll();
    }

    private Border BuildLeftPanel(OfflineKitInfo kit)
    {
        var card = ArchiveUi.Card(14, 0);
        var stack = new StackPanel();
        ArchiveUi.SubHeader(stack, "主武器 · 4 层专长 · 瞄具 · 涂装 · 近战与配备",
            ArchiveUi.Text(kit.Meta.Label, 11, "TextSecondary"));

        var primaries = kit.Weapons.GetValueOrDefault("0") ?? [];
        var wepSearch = LoadoutUi.Search(_weaponSearch, 220);
        wepSearch.Name = "PrimarySearch";
        wepSearch.TextChanged += (_, _) => { _weaponSearch = wepSearch.Text; RefreshPrimaryCombo(); };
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
        topRow.Children.Add(wepSearch);
        topRow.Children.Add(combo);
        topRow.Children.Add(ArchiveUi.Text("", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(8, 0, 0, 0)));
        stack.Children.Add(topRow);

        FillPrimaryCombo(kit, combo, _weaponSearch);
        var countTb = (TextBlock)topRow.Children[2];
        countTb.Name = "PrimaryCount";
        UpdatePrimaryComboCount(kit, wepSearch, countTb);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem item && item.Tag is string name)
            {
                if (_draft.Weapons.GetValueOrDefault("0") == name) return;
                _draft.Weapons["0"] = name;
                combo.Tag = name;
                _draft.Sight = null;
                _draft.Skin = null;
                _draft.PartSkins.Clear();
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

    private void RefreshPrimaryCombo()
    {
        var combo = FindVisualChild<ComboBox>(Root, "PrimaryCombo");
        var kit = CurrentKit;
        if (combo is null || kit is null) return;
        var old = _draft.Weapons.GetValueOrDefault("0");
        FillPrimaryCombo(kit, combo, _weaponSearch);
        if (!string.IsNullOrWhiteSpace(old))
        {
            var hit = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == old);
            if (hit is not null) combo.SelectedItem = hit;
        }
        var countTb = FindVisualChild<TextBlock>(Root, "PrimaryCount");
        if (countTb is not null) UpdatePrimaryComboCount(kit, FindVisualChild<TextBox>(Root, "PrimarySearch"), countTb);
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

        var box = LoadoutUi.SectionBox("4 层专长树（每层 1 项 · 数值实时预览 · 只读展示）",
            $"已选 {selectedIndices.Count} / 4 层", top: 0);
        var body = LoadoutUi.Body(box);

        foreach (var tier in w.SpecTree.Select(n => n.Tier).Distinct().OrderBy(t => t))
        {
            var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
            row.Children.Add(ArchiveUi.Text($"第 {tier + 1} 层", 10.5, "TextSecondary", bold: true,
                vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 10, 0)));
            foreach (var node in w.SpecTree.Where(n => n.Tier == tier).OrderBy(n => n.Col))
            {
                var locked = node.Parents.Count > 0 && !node.Parents.Any(selectedIndices.Contains);
                row.Children.Add(LoadoutUi.Tile(node.Name, node.Desc, node.ImageUrl,
                    selectedIndices.Contains(node.Index), () => ToggleSpec(node), locked: locked,
                    tileWidth: 152, tileHeight: 62, iconWidth: 52, iconHeight: 26,
                    tooltip: $"{node.Name}：{node.Desc}"));
            }
            body.Children.Add(row);
        }
        var reset = LoadoutUi.ActionButton("重置专长", false, () =>
        {
            _draft.Specs.Clear();
            RenderAll();
        });
        reset.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(reset);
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
            tileWidth: 118, tileHeight: 66, tooltip: "默认原厂瞄具"));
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
                }, locked: !s.Loaded, tileWidth: 118, tileHeight: 66, iconWidth: 40, iconHeight: 30,
                tooltip: s.Desc));
        }
        body.Children.Add(wrap);
        stack.Children.Add(box);
    }

    private void BuildSkins(StackPanel stack)
    {
        var w = SelectedPrimary;
        if (w is null) return;
        var search = LoadoutUi.Search(_skinSearch, 240);
        search.TextChanged += (_, _) => { _skinSearch = search.Text; RefreshSkinGrid(); };
        var box = LoadoutUi.SectionBox("整枪涂装（官方材质预览）", null, top: 0);
        var body = LoadoutUi.Body(box);
        search.Name = "SkinSearch";
        body.Children.Add(search);
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        wrap.Name = "SkinWrap";
        body.Children.Add(wrap);
        FillSkinGrid(w, wrap, search);
        stack.Children.Add(box);
    }

    private void RefreshSkinGrid()
    {
        var w = SelectedPrimary;
        var wrap = FindVisualChild<WrapPanel>(Root, "SkinWrap");
        var search = FindVisualChild<TextBox>(Root, "SkinSearch");
        if (w is null || wrap is null) return;
        FillSkinGrid(w, wrap, search);
    }

    private void FillSkinGrid(OfflineWeaponInfo w, WrapPanel wrap, TextBox? search)
    {
        wrap.Children.Clear();
        wrap.Children.Add(LoadoutUi.Tile("默认原皮", "", null,
            string.IsNullOrWhiteSpace(_draft.Skin), () => { _draft.Skin = null; RenderAll(); },
            tileWidth: 94, tileHeight: 62, iconWidth: 66, iconHeight: 26, tooltip: "默认涂装"));
        var q = (search?.Text ?? "").Trim();
        var skins = w.Skins.Where(s => string.IsNullOrWhiteSpace(q)
            || s.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
            || s.Key.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var s in skins)
        {
            wrap.Children.Add(LoadoutUi.Tile(s.Label, s.Key, s.ImageUrl, _draft.Skin == s.Key, () =>
            {
                if (string.IsNullOrWhiteSpace(_draft.Weapons.GetValueOrDefault("0")))
                    _draft.Weapons["0"] = w.Name;
                _draft.Skin = s.Key;
                RenderAll();
            }, tileWidth: 94, tileHeight: 62, iconWidth: 66, iconHeight: 26, tooltip: $"{s.Label} ({s.Key})"));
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
            var combo = new ComboBox { Width = 190, Height = 26, Margin = new Thickness(0, 3, 0, 0), FontSize = 11 };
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
            var combo = new ComboBox { Height = 26, Margin = new Thickness(0, 3, 0, 0), FontSize = 11 };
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

        var search = LoadoutUi.Search(_charSearch, 220);
        search.TextChanged += (_, _) => { _charSearch = search.Text; RefreshCharGrid(); };
        var top = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(search);
        stack.Children.Add(top);

        var charWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        charWrap.Name = "CharWrap";
        foreach (var ch in kit.Characters)
        {
            if (!string.IsNullOrWhiteSpace(_charSearch) &&
                !ch.Label.Contains(_charSearch, StringComparison.OrdinalIgnoreCase) &&
                !ch.Name.Contains(_charSearch, StringComparison.OrdinalIgnoreCase)) continue;
            charWrap.Children.Add(LoadoutUi.Tile(ch.Label, ch.IsElite ? "精英英雄" : "士兵",
                ch.ImageUrl, _draft.Char == ch.Id, () =>
                {
                    _draft.Char = ch.Id;
                    _draft.Outfits.Clear();
                    RenderAll();
                }, tileWidth: 108, tileHeight: 60, iconWidth: 56, iconHeight: 24));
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
                        }, tileWidth: 100, tileHeight: 62, iconWidth: 50, iconHeight: 26));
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

    private void RefreshCharGrid()
    {
        var wrap = FindVisualChild<WrapPanel>(Root, "CharWrap");
        var kit = CurrentKit;
        if (wrap is null || kit is null) return;
        wrap.Children.Clear();
        foreach (var ch in kit.Characters)
        {
            if (!string.IsNullOrWhiteSpace(_charSearch) &&
                !ch.Label.Contains(_charSearch, StringComparison.OrdinalIgnoreCase) &&
                !ch.Name.Contains(_charSearch, StringComparison.OrdinalIgnoreCase)) continue;
            wrap.Children.Add(LoadoutUi.Tile(ch.Label, ch.IsElite ? "精英英雄" : "士兵",
                ch.ImageUrl, _draft.Char == ch.Id, () =>
                {
                    _draft.Char = ch.Id;
                    _draft.Outfits.Clear();
                    RenderAll();
                }, tileWidth: 108, tileHeight: 60, iconWidth: 56, iconHeight: 24));
        }
    }

    private void RenderActionBar()
    {
        var bar = ArchiveUi.Card(12, 0);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var summary = ArchiveUi.Text("", 11.5, "TextSecondary", vertical: VerticalAlignment.Center,
            wrap: TextWrapping.Wrap);
        summary.Name = "InfantrySummary";
        Grid.SetColumn(summary, 0);
        grid.Children.Add(summary);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btns.Children.Add(LoadoutUi.ActionButton("备份 / 回退", false, ShowBackups));
        btns.Children.Add(LoadoutUi.ActionButton("清空该兵种", false, () =>
        {
            if (string.IsNullOrWhiteSpace(_kitKey)) return;
            var allKeys = _state?.Kits.Select(k => k.Key).ToList() ?? [];
            var disk = ReadKitSnapshot(_dataDir, _playerName, _kitKey);
            if (!string.Equals(disk, _fileSnapshot, StringComparison.Ordinal)
                && MessageBox.Show("游戏内已修改当前兵种配置，仍要清空吗？", "配装冲突",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                LoadDraft();
                _lastConflictSignature = "";
                RenderAll();
                return;
            }
            LoadoutPresetService.ClearKit(_dataDir, _playerName, _kitKey, _syncDualRole, allKeys);
            LoadDraft();
            _lastConflictSignature = "";
            RenderAll();
        }));
        btns.Children.Add(LoadoutUi.ActionButton("保存并热重载", true, () =>
        {
            if (string.IsNullOrWhiteSpace(_kitKey) || string.IsNullOrWhiteSpace(_dataDir)) return;
            var disk = ReadKitSnapshot(_dataDir, _playerName, _kitKey);
            if (!string.Equals(disk, _fileSnapshot, StringComparison.Ordinal))
            {
                var adopt = MessageBox.Show(
                    "游戏内已修改当前兵种配置。\n\n是 = 采用游戏内最新配置；\n否 = 用 BFL 当前草稿覆盖并保存。",
                    "配装冲突", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (adopt == MessageBoxResult.Yes)
                {
                    LoadDraft();
                    _lastConflictSignature = "";
                    RenderAll();
                    return;
                }
            }
            var allKeys = _state?.Kits.Select(k => k.Key).ToList() ?? [];
            var targets = LoadoutPresetService.SaveKit(_dataDir, _playerName, _kitKey, _draft,
                _syncDualRole, allKeys, _mirrorAllKits, _state?.Kits);
            LoadDraft();
            _lastConflictSignature = "";
            RenderAll();
            MessageBox.Show($"已保存至 {targets.Count} 个兵种槽位，Tonga 自动热重载，下次部署生效。"
                            + "原 preset.txt 已自动备份。", "保存成功",
                MessageBoxButton.OK, MessageBoxImage.Information);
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
        tb.Text = parts.Count > 1 ? string.Join("  |  ", parts) : "准备就绪";
    }

    private void ShowBackups() => LoadoutBackupDialog.Show(Window.GetWindow(this), _dataDir, () =>
    {
        LoadDraft();
        _lastConflictSignature = "";
        RenderAll();
    });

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
