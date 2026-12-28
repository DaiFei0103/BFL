using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>
/// 战地 5「载具档案」：浏览与编辑载具外观（涂装 / 车体装饰 / 炮塔装饰）与官方 6 层专长树。
/// 保存直接写游戏配装存档 loadouts.json 的载具外观与 talents（游戏运行中拒绝写、写前自动备份）。
/// </summary>
public sealed partial class ArchiveVehicleView : UserControl
{
    private GameProfile _profile = new() { Family = GameFamily.BF5 };
    private OfflineCompanyState? _state;
    private string _playerName = "";
    private string _dataDir = "";
    private Dictionary<string, List<string>> _vehiclePresets = new(StringComparer.Ordinal);

    private string _faction = "ALL";
    private string _category = "ALL";
    private string _vehId = "";
    private string _variantId = "";
    private readonly Dictionary<string, string?> _slotSelections = new(StringComparer.Ordinal);
    private readonly HashSet<int> _specIdx = [];
    private bool _vehSpecExpanded;
    private string? _chassisDressing;
    private string? _turretDressing;
    private string? _skin;
    private bool _initialized;
    private string _vpSnapshot = "";
    private long _loadoutsWriteTicks;
    private string? _preferredVehicleKey;
    private GameVehicleOverlayInfo? _gameOverlay;
    private string _lastConflictSignature = "";
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    public ArchiveVehicleView()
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
        ReloadPresets();
        if (string.IsNullOrWhiteSpace(_vehId) || _state.Vehicles.All(v => v.Id != _vehId))
            _vehId = _state.Vehicles.FirstOrDefault()?.Id ?? "";
        SelectVehicle(_vehId);
    }

    private void ReloadPresets()
    {
        var (_, vehicles) = LoadoutPresetService.Read(_dataDir);
        _vehiclePresets = vehicles.GetValueOrDefault(_playerName) ?? new(StringComparer.Ordinal);
    }

    /// <summary>
    /// 外观始终以游戏配装存档 loadouts.json 为准；本地旧 VP 预设只提供专长树的战斗槽位参考，不再参与涂装显示。
    /// </summary>
    private List<string> GetDisplayTokens(string vid, OfflineVehicleInfo? v = null, GameVehicleOverlayInfo? overlay = null)
    {
        var tokens = _vehiclePresets.TryGetValue(vid, out var t) ? new List<string>(t) : [];
        v ??= _state?.Vehicles.FirstOrDefault(x => x.Id == vid);
        if (v is null) return tokens;

        var strip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in v.Skins) strip.Add(x.Token);
        foreach (var x in v.ChassisDressings) strip.Add(x.Token);
        foreach (var x in v.TurretDressings) strip.Add(x.Token);
        tokens.RemoveAll(x => strip.Contains(x));

        if (overlay is { HasRecord: true })
        {
            foreach (var tok in overlay.Tokens)
                if (!tokens.Contains(tok, StringComparer.OrdinalIgnoreCase)) tokens.Add(tok);
        }
        return tokens;
    }

    private string AppearanceSnapshot() =>
        $"{_skin}|{_chassisDressing}|{_turretDressing}|{string.Join(",", _specIdx.OrderBy(x => x))}";

    private bool IsDirty => !string.Equals(AppearanceSnapshot(), _vpSnapshot, StringComparison.OrdinalIgnoreCase);

    private static string? DefaultSkinToken(OfflineVehicleInfo v) =>
        v.Skins.FirstOrDefault(x => GameLoadoutWriter.IsDefaultVehicleSkin(v.Id, x.Token))?.Token;

    private void ApplySavedAppearanceTokens(OfflineVehicleInfo v, List<string>? overlayTokens)
    {
        var set = new HashSet<string>((overlayTokens ?? new List<string>()).Select(x => x.ToLowerInvariant()),
            StringComparer.OrdinalIgnoreCase);
        _skin = v.Skins.FirstOrDefault(x => set.Contains(x.Token.ToLowerInvariant()))?.Token ?? DefaultSkinToken(v);
        _chassisDressing = v.ChassisDressings.FirstOrDefault(x => set.Contains(x.Token.ToLowerInvariant()))?.Token
                           ?? v.ChassisDressings.FirstOrDefault(x => x.IsDefault)?.Token;
        _turretDressing = v.TurretDressings.FirstOrDefault(x => set.Contains(x.Token.ToLowerInvariant()))?.Token
                          ?? v.TurretDressings.FirstOrDefault(x => x.IsDefault)?.Token;
        _vpSnapshot = AppearanceSnapshot();
    }

    /// <summary>把 loadouts.json 车辆条目里的 talents（slot=Tier 0..5，talent=资产 GUID bytes_le）回显到当前子型号专长树上。</summary>
    private void ApplyGameTalentsToSpecIdx(OfflineVehicleVariant? vr)
    {
        if (vr?.SpecTree is null) return;
        if (_gameOverlay is not { HasRecord: true, HasTalentsArray: true }) return;
        // 防止回退读到了同车其它子型号的条目后串过来
        var expectedKey = GameLoadoutWriter.GetCustomizationEntryKey(vr.Asset);
        if (expectedKey is not null && !string.IsNullOrWhiteSpace(_gameOverlay.EntryKey)
            && !string.Equals(_gameOverlay.EntryKey, expectedKey, StringComparison.OrdinalIgnoreCase))
            return;

        _specIdx.Clear();
        foreach (var (slot, hex) in _gameOverlay.TalentEntries)
        {
            var hit = vr.SpecTree.Nodes.FirstOrDefault(n =>
                string.Equals(TalentGuidService.VehicleTalentHex(n.Token), hex, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) _specIdx.Add(hit.Index);
        }
        _vpSnapshot = AppearanceSnapshot();
    }

    private static string? PreferredEntryKey(OfflineVehicleVariant? vr)
    {
        if (vr is null) return null;
        return GameLoadoutWriter.GetCustomizationEntryKey(vr.Asset) ?? "";
    }

    private void CheckExternalChange()
    {
        if (!_initialized || _state is null) return;
        var ticks = GameLoadoutService.GetLoadoutsLastWriteTicks();
        if (ticks == _loadoutsWriteTicks) return;
        _loadoutsWriteTicks = ticks;
        if (!IsDirty)
        {
            ReloadCurrentVehicleAppearance();
            return;
        }
        var sig = ticks.ToString();
        if (sig == _lastConflictSignature) return;
        _lastConflictSignature = sig;
        var adopt = MessageBox.Show(
            "游戏配装存档 loadouts.json 已被外部修改（可能是游戏内保存），而 BFL 中也有未保存的外观改动。\n\n"
            + "是 = 采用存档最新外观；\n否 = 保留 BFL 当前草稿。",
            "载具外观外部变更", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (adopt == MessageBoxResult.Yes) ReloadCurrentVehicleAppearance();
    }

    private void ReloadCurrentVehicleAppearance()
    {
        var v = CurrentVehicle;
        if (v is null) return;
        _preferredVehicleKey = GameLoadoutWriter.GetKnownVehicleEntryKey(v.Id, CurrentVariant?.Asset) ?? _preferredVehicleKey;
        _gameOverlay = GameLoadoutService.GetVehicleOverlay(v, _preferredVehicleKey);
        ApplySavedAppearanceTokens(v, _gameOverlay?.Tokens);
        InitVariantFromSaved(CurrentVariant, new HashSet<string>(
            (_vehiclePresets.GetValueOrDefault(v.Id) ?? []).Select(x => x.ToLowerInvariant()),
            StringComparer.OrdinalIgnoreCase));
        ApplyGameTalentsToSpecIdx(CurrentVariant);
        _vpSnapshot = AppearanceSnapshot();
        _loadoutsWriteTicks = GameLoadoutService.GetLoadoutsLastWriteTicks();
        RenderAll();
    }

    private OfflineVehicleInfo? CurrentVehicle =>
        _state?.Vehicles.FirstOrDefault(v => v.Id == _vehId);

    private OfflineVehicleVariant? CurrentVariant
    {
        get
        {
            var v = CurrentVehicle;
            if (v is null || v.Variants.Count == 0) return null;
            return v.Variants.FirstOrDefault(x => x.Id == _variantId) ?? v.Variants[0];
        }
    }

    private void RenderUnavailable()
    {
        Root.Children.Clear();
        ArchiveUi.AddTitleTip(Root, "载具修改", "本机离线连队目录只读探测");
        ArchiveUi.AddEmpty(Root, "离线连队尚未就绪", OfflineCompanyStateService.DescribeUnavailable());
    }

    private void RenderAll()
    {
        if (!_initialized || _state is null) return;
        Root.Children.Clear();
        ArchiveUi.AddTitleTip(Root, "载具修改",
            "当前玩家 " + _playerName + " · 保存写入游戏配装存档（需先关闭游戏，写前自动备份）"
            + (_gameOverlay is { HasRecord: true } ? " · 已载入游戏内配装（loadouts.json）" : "")
            + (OfflineCompanyStateService.LastLoadDegraded ? " · 当前为缓存浏览：" + OfflineCompanyStateService.LastLoadNote : ""));
        RenderActionBar();
        RenderFilterBar();

        Root.Children.Add(BuildListPanel());
        Root.Children.Add(BuildEditorPanel());
    }

    private void RenderFilterBar()
    {
        if (_state is null) return;
        var bar = ArchiveUi.Card(12, 12);
        var stack = new StackPanel();
        var row1 = new WrapPanel { Orientation = Orientation.Horizontal };
        row1.Children.Add(ArchiveUi.Text("阵营", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 8, 0)));
        row1.Children.Add(LoadoutUi.Seg("全部", _faction == "ALL", () => { _faction = "ALL"; RenderAll(); }));
        foreach (var f in _state.Vehicles.Select(v => (v.Faction, v.FactionZh)).Distinct())
            row1.Children.Add(LoadoutUi.Seg(f.FactionZh, _faction == f.Faction, () => { _faction = f.Faction; RenderAll(); }));
        row1.Children.Add(ArchiveUi.Text("分类", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(14, 0, 8, 0)));
        row1.Children.Add(LoadoutUi.Seg("全部", _category == "ALL", () => { _category = "ALL"; RenderAll(); }));
        foreach (var c in _state.Vehicles.Select(v => (v.Category, v.CategoryZh)).Distinct())
            row1.Children.Add(LoadoutUi.Seg(c.CategoryZh, _category == c.Category, () => { _category = c.Category; RenderAll(); }));
        stack.Children.Add(row1);

        bar.Child = stack;
        Root.Children.Add(bar);
    }

    private List<OfflineVehicleInfo> FilteredVehicles()
    {
        if (_state is null) return [];
        return _state.Vehicles.Where(v =>
            (_faction == "ALL" || v.Faction == _faction)
            && (_category == "ALL" || v.Category == _category))
            .OrderBy(v => v.Faction).ThenBy(v => v.Label).ToList();
    }

    private Border BuildListPanel()
    {
        var card = ArchiveUi.Card(14, 12);
        var stack = new StackPanel();
        var list = FilteredVehicles();
        ArchiveUi.SubHeader(stack, "选择载具", ArchiveUi.Text($"{list.Count} 辆", 11, "TextSecondary"));
        var host = ArchiveUi.CardGrid(4, 14);
        host.Name = "VehicleListHost";
        FillVehicleList(host, list);
        stack.Children.Add(host);
        card.Child = stack;
        return card;
    }

    private void FillVehicleList(Panel host, List<OfflineVehicleInfo> list)
    {
        host.Children.Clear();
        if (list.Count == 0)
        {
            ArchiveUi.AddEmpty(host, "无匹配载具", "当前筛选条件下没有载具。");
            return;
        }
        foreach (var v in list)
        {
            var selected = v.Id == _vehId;
            var row = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 10, 10),
                Cursor = Cursors.Hand,
            };
            row.SetResourceReference(Border.BackgroundProperty, selected ? "AccentSoft" : "CardBg");
            row.SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "CardBorder");
            row.BorderThickness = new Thickness(selected ? 1.4 : 1);

            var content = new StackPanel();
            content.Children.Add(LoadoutUi.Icon(v.ImageUrl, 92, 36, v.Category == "aircraft" ? "✈" : "🚜"));
            var name = ArchiveUi.Text(v.Label, 12, selected ? "Accent" : "TextPrimary", bold: true,
                horizontal: HorizontalAlignment.Center, margin: new Thickness(0, 6, 0, 0));
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            content.Children.Add(name);
            var savedN = _vehiclePresets.GetValueOrDefault(v.Id)?.Count ?? 0;
            content.Children.Add(ArchiveUi.Text(
                $"{v.FactionZh} · {v.CategoryZh}" + (savedN > 0 ? $" · 已配 {savedN} 项" : ""),
                10.5, "TextSecondary", horizontal: HorizontalAlignment.Center,
                margin: new Thickness(0, 3, 0, 0)));
            row.Child = content;
            row.MouseLeftButtonUp += (_, _) => SelectVehicle(v.Id);
            host.Children.Add(row);
        }
    }

    private void RenderListOnly()
    {
        var host = FindVisualChild<Panel>(Root, "VehicleListHost");
        if (host is not null) FillVehicleList(host, FilteredVehicles());
    }

    private void SelectVehicle(string vid)
    {
        if (!string.Equals(_vehId, vid, StringComparison.Ordinal)) _vehSpecExpanded = false;
        _vehId = vid;
        var v = CurrentVehicle;
        _loadoutsWriteTicks = GameLoadoutService.GetLoadoutsLastWriteTicks();
        if (v is null) { _gameOverlay = null; _vpSnapshot = ""; RenderAll(); return; }

        // 子型号优先保留当前选择（同车变体间切换时不重置），否则取第一个。
        var vrSel = v.Variants.FirstOrDefault(x => x.Id == _variantId) ?? v.Variants.FirstOrDefault();
        _variantId = vrSel?.Id ?? "";
        _preferredVehicleKey = PreferredEntryKey(vrSel) ?? GameLoadoutWriter.GetKnownVehicleEntryKey(v.Id, vrSel?.Asset);
        _gameOverlay = GameLoadoutService.GetVehicleOverlay(v, _preferredVehicleKey);

        var saved = GetDisplayTokens(vid, v, _gameOverlay);
        var savedLower = new HashSet<string>(saved.Select(x => x.ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
        InitVariantFromSaved(vrSel, savedLower);
        ApplySavedAppearanceTokens(v, _gameOverlay?.Tokens);
        ApplyGameTalentsToSpecIdx(vrSel);
        _vpSnapshot = AppearanceSnapshot();
        RenderAll();
    }

    private static string? MatchItemInSlot(OfflineVehicleSlot slot, HashSet<string> savedLower)
    {
        foreach (var it in slot.Items)
            if (savedLower.Contains(it.Token.ToLowerInvariant())) return it.Token;
        foreach (var it in slot.Items)
            foreach (var lt in it.LegacyTokens)
                if (savedLower.Contains(lt.ToLowerInvariant())) return it.Token;
        return null;
    }

    private void InitVariantFromSaved(OfflineVehicleVariant? vr, HashSet<string> savedLower)
    {
        _slotSelections.Clear();
        _specIdx.Clear();
        if (vr is null) return;
        foreach (var sl in vr.Slots)
            _slotSelections[sl.Slot] = MatchItemInSlot(sl, savedLower)
                                       ?? (!sl.AllowNone ? sl.DefaultToken : null);
        if (vr.SpecTree is not null)
        {
            var active = new HashSet<string>(_slotSelections.Values.Where(x => x is not null)
                .Select(x => x!.ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
            foreach (var n in vr.SpecTree.Nodes)
                if (active.Contains(n.Token.ToLowerInvariant())) _specIdx.Add(n.Index);
        }
    }

    private List<string> BuildTokens()
    {
        var v = CurrentVehicle;
        if (v is null) return [];
        var outList = new List<string>();
        var vr = CurrentVariant;
        if (vr is not null)
            foreach (var sl in vr.Slots)
                if (!string.IsNullOrWhiteSpace(_slotSelections.GetValueOrDefault(sl.Slot)))
                    outList.Add(_slotSelections[sl.Slot]!);
        if (!string.IsNullOrWhiteSpace(_skin)) outList.Add(_skin);
        if (!string.IsNullOrWhiteSpace(_chassisDressing)
            && v.ChassisDressings.FirstOrDefault(x => x.Token == _chassisDressing) is { IsDefault: false })
            outList.Add(_chassisDressing);
        if (!string.IsNullOrWhiteSpace(_turretDressing)
            && v.TurretDressings.FirstOrDefault(x => x.Token == _turretDressing) is { IsDefault: false })
            outList.Add(_turretDressing);
        return outList.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private Border BuildEditorPanel()
    {
        var card = ArchiveUi.Card(14, 0);
        var stack = new StackPanel();
        var v = CurrentVehicle;
        if (v is null)
        {
            ArchiveUi.AddEmpty(stack, "请选择上方载具", "选择载具后可编辑专长与涂装。");
            card.Child = stack;
            return card;
        }
        ArchiveUi.SubHeader(stack, $"{v.Label}（{v.FactionZh} · {v.CategoryZh}）",
            ArchiveUi.Text("载具专长与涂装", 11, "TextSecondary"));

        if (_gameOverlay is { HasRecord: true, HasTalentsArray: true })
        {
            stack.Children.Add(ArchiveUi.Text(
                "专长树已与游戏配装存档同步（每层选一项）。点「保存」会把 6 层专长与涂装一起写入游戏，存档里失效的旧专长 ID 也会一并修正。",
                10.5, "TextSecondary", wrap: TextWrapping.Wrap, margin: new Thickness(0, 0, 0, 8)));
        }

        var hero = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hero.Children.Add(LoadoutUi.Icon(v.ImageUrl, 150, 52, v.Category == "aircraft" ? "✈" : "🚜"));
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        info.Children.Add(ArchiveUi.Text(v.Desc, 11, "TextSecondary", wrap: TextWrapping.Wrap));
        if (v.Stats is not null)
        {
            info.Children.Add(ArchiveUi.StatBar("加速", $"{v.Stats.Acceleration:0}",
                Math.Clamp(v.Stats.Acceleration, 2, 100), top: 4));
            info.Children.Add(ArchiveUi.StatBar("防护", $"{v.Stats.Defense:0}",
                Math.Clamp(v.Stats.Defense, 2, 100), gold: true, top: 2));
            info.Children.Add(ArchiveUi.StatBar("火力", $"{v.Stats.Offense:0}",
                Math.Clamp(v.Stats.Offense, 2, 100), top: 2));
        }
        Grid.SetColumn(info, 1);
        hero.Children.Add(info);
        stack.Children.Add(hero);

        if (v.Variants.Count > 1)
        {
            var varRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            varRow.Children.Add(ArchiveUi.Text("子型号", 11, "TextSecondary",
                vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 8, 0)));
            foreach (var vr in v.Variants)
                varRow.Children.Add(LoadoutUi.Seg(vr.Label, vr.Id == _variantId, () =>
                {
                    _variantId = vr.Id;
                    _preferredVehicleKey = PreferredEntryKey(vr) ?? GameLoadoutWriter.GetKnownVehicleEntryKey(v.Id, vr.Asset);
                    _gameOverlay = GameLoadoutService.GetVehicleOverlay(v, _preferredVehicleKey);
                    InitVariantFromSaved(vr, new HashSet<string>(
                        (_vehiclePresets.GetValueOrDefault(v.Id) ?? []).Select(x => x.ToLowerInvariant()),
                        StringComparer.OrdinalIgnoreCase));
                    ApplySavedAppearanceTokens(v, _gameOverlay?.Tokens);
                    ApplyGameTalentsToSpecIdx(vr);
                    _vpSnapshot = AppearanceSnapshot();
                    RenderAll();
                }));
            stack.Children.Add(varRow);
        }

        var vrCur = CurrentVariant;
        if (vrCur is null) { card.Child = stack; return card; }

        BuildVehicleSpecTree(stack, vrCur);
        BuildDressings(stack, v);
        card.Child = stack;
        return card;
    }

    private void BuildVehicleSpecTree(StackPanel stack, OfflineVehicleVariant vr)
    {
        var tree = vr.SpecTree;
        if (tree is null || tree.Nodes.Count == 0) return;
        var cols = Math.Max(3, tree.Nodes.Max(n => n.Col) + 1);

        // 载具专长同样折叠展示，默认收起不占位置。
        var card = ArchiveUi.Card(14, 12);
        card.Margin = new Thickness(0, 0, 0, 12);
        var outer = new StackPanel();

        var head = new Grid { Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "点击展开或收起载具专长树。" };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        var chevron = ArchiveUi.Text(_vehSpecExpanded ? "▾" : "▸", 12.5, "Accent", bold: true,
            margin: new Thickness(0, 0, 6, 0), vertical: VerticalAlignment.Center);
        left.Children.Add(chevron);
        left.Children.Add(ArchiveUi.Text("官方载具专长树", 12, "TextPrimary", bold: true, vertical: VerticalAlignment.Center));
        Grid.SetColumn(left, 0);
        head.Children.Add(left);

        var right = ArchiveUi.Text(
            _vehSpecExpanded ? $"当前勾选 {_specIdx.Count} / {tree.Tiers} 层 · 保存写入游戏 · 点击收起" : $"当前勾选 {_specIdx.Count} 项 · 点击展开专长树",
            11, "TextSecondary", vertical: VerticalAlignment.Center);
        Grid.SetColumn(right, 1);
        head.Children.Add(right);
        outer.Children.Add(head);

        var body = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = _vehSpecExpanded ? Visibility.Visible : Visibility.Collapsed,
        };
        var built = false;
        void EnsureBuilt()
        {
            if (built) return;
            FillVehicleSpecTreeBody(body, vr, tree, cols);
            built = true;
        }
        if (_vehSpecExpanded) EnsureBuilt();
        outer.Children.Add(body);

        head.MouseLeftButtonUp += (_, _) =>
        {
            _vehSpecExpanded = !_vehSpecExpanded;
            EnsureBuilt();
            body.Visibility = _vehSpecExpanded ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = _vehSpecExpanded ? "▾" : "▸";
            right.Text = _vehSpecExpanded
                ? $"当前勾选 {_specIdx.Count} / {tree.Tiers} 层 · 保存写入游戏 · 点击收起"
                : $"当前勾选 {_specIdx.Count} 项 · 点击展开专长树";
        };

        card.Child = outer;
        stack.Children.Add(card);
    }

    private void FillVehicleSpecTreeBody(StackPanel body, OfflineVehicleVariant vr, OfflineVehicleSpecTree tree, int cols)
    {
        // 路线列头：固定列位，保证三条路线上下对齐
        var header = LoadoutUi.SpecTierRow(cols, "层级");
        var heads = header.Children.OfType<Grid>().First();
        for (var c = 0; c < cols; c++)
            heads.Children.Add(ArchiveUi.Text($"路线 {c + 1}",
                11, "TextSecondary", bold: true, horizontal: HorizontalAlignment.Center));
        body.Children.Add(header);

        var colByIndex = tree.Nodes.ToDictionary(n => n.Index, n => n.Col);
        for (var tier = 0; tier < tree.Tiers; tier++)
        {
            if (tier > 0)
            {
                var children = tree.Nodes.Where(n => n.Tier == tier)
                    .Select(n => (n.Index, n.Col, (IReadOnlyList<int>)n.Parents)).ToList();
                body.Children.Add(LoadoutUi.SpecConnectors(cols, children, colByIndex, i => _specIdx.Contains(i)));
            }
            var row = LoadoutUi.SpecTierRow(cols, $"第 {tier + 1} 层");
            var cells = (Grid)row.Children[1];
            foreach (var n in tree.Nodes.Where(n => n.Tier == tier).OrderBy(n => n.Col))
            {
                var locked = n.Parents.Count > 0 && !n.Parents.Any(_specIdx.Contains);
                var tile = LoadoutUi.Tile(n.Label, n.Desc, n.ImageUrl, _specIdx.Contains(n.Index),
                    () => ToggleVehicleSpec(vr, n), locked: locked,
                    tileHeight: 96, iconWidth: 68, iconHeight: 30,
                    tooltip: $"{n.Label}：{n.Desc}",
                    wrapSubtitle: true, titleSize: 12, subtitleSize: 10.5, fillWidth: true);
                Grid.SetColumn(tile, Math.Clamp(n.Col, 0, cols - 1));
                cells.Children.Add(tile);
            }
            body.Children.Add(row);
        }
    }

    private void ToggleVehicleSpec(OfflineVehicleVariant vr, OfflineVehicleSpecNode target)
    {
        var nodes = vr.SpecTree?.Nodes ?? [];
        var byIdx = nodes.ToDictionary(n => n.Index);
        if (!_specIdx.Add(target.Index)) _specIdx.Remove(target.Index);
        else
        {
            foreach (var n in nodes.Where(n => n.Tier == target.Tier)) _specIdx.Remove(n.Index);
            _specIdx.Add(target.Index);
            var cur = target;
            var guard = 0;
            while (cur is not null && cur.Parents.Count > 0 && guard++ < 8)
            {
                if (cur.Parents.Any(_specIdx.Contains)) break;
                var parent = cur.Parents.Select(pi => byIdx.GetValueOrDefault(pi)).Where(p => p is not null)
                    .OrderBy(p => Math.Abs(p!.Col - cur.Col)).FirstOrDefault();
                if (parent is null) break;
                foreach (var n in nodes.Where(n => n.Tier == parent.Tier)) _specIdx.Remove(n.Index);
                _specIdx.Add(parent.Index);
                cur = parent;
            }
        }
        bool changed;
        do
        {
            changed = false;
            foreach (var idx in _specIdx.ToList())
            {
                var n = byIdx.GetValueOrDefault(idx);
                if (n is not null && n.Parents.Count > 0 && !n.Parents.Any(_specIdx.Contains))
                {
                    _specIdx.Remove(idx);
                    changed = true;
                }
            }
        } while (changed);

        // 与工作台一致：把专精路径映射到 6 个互斥战斗槽位
        foreach (var sl in vr.Slots)
            _slotSelections[sl.Slot] = !sl.AllowNone ? sl.DefaultToken : null;
        foreach (var n in nodes.Where(n => _specIdx.Contains(n.Index)).OrderBy(n => n.Tier))
        {
            var sl = vr.Slots.FirstOrDefault(s => s.Slot == n.Slot && s.Items.Any(it => it.Token == n.Token));
            if (sl is not null) _slotSelections[sl.Slot] = n.Token;
        }
        RenderAll();
    }

    private void BuildDressings(StackPanel stack, OfflineVehicleInfo v)
    {
        BuildDressingRow(stack, "车体装饰", v.ChassisDressings, _chassisDressing, t => _chassisDressing = t);
        BuildDressingRow(stack, "炮塔装饰", v.TurretDressings, _turretDressing, t => _turretDressing = t);
        // 过滤掉目录里混入的其它车型占位皮肤（如 Puma/灰狗里的 LVT 五项占位），只展示本车真实涂装。
        var realSkins = v.Skins.Where(x => !GameLoadoutWriter.IsVehicleSkinUnsupported(v.Id, x.Token)).ToList();
        BuildDressingRow(stack, "载具涂装", realSkins, _skin, t => _skin = t);
    }

    private void BuildDressingRow(StackPanel stack, string title, List<OfflineVehicleDressing> items,
        string? current, System.Action<string?> setter)
    {
        if (items.Count == 0) return;
        var box = LoadoutUi.SectionBox(title, $"{items.Count} 款", top: 0);
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        if (title != "载具涂装")
        {
            var defIcon = items.FirstOrDefault(x => x.IsDefault)?.ImageUrl;
            wrap.Children.Add(LoadoutUi.Tile("默认", "", defIcon, string.IsNullOrWhiteSpace(current)
                || items.FirstOrDefault(x => x.Token == current)?.IsDefault == true,
                () => { setter(items.FirstOrDefault(x => x.IsDefault)?.Token); RenderAll(); },
                tileWidth: 120, tileHeight: 106, iconWidth: 64, iconHeight: 64, tooltip: "默认外观"));
        }
        foreach (var it in items)
        {
            wrap.Children.Add(LoadoutUi.Tile(it.Label, "", it.ImageUrl, current == it.Token, () =>
            {
                setter(current == it.Token && !it.IsDefault ? null : it.Token);
                RenderAll();
            }, tileWidth: 120, tileHeight: 106, iconWidth: 64, iconHeight: 64, tooltip: it.Label));
        }
        LoadoutUi.Body(box).Children.Add(wrap);
        stack.Children.Add(box);
    }

    private void RenderActionBar()
    {
        var bar = ArchiveUi.Card(12, 12);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var summary = ArchiveUi.Text(
            (CurrentVehicle is null ? "未选择载具" : $"{CurrentVehicle.Label} · 专长 {_specIdx.Count} 项")
            + (_gameOverlay is { HasRecord: true } && !IsDirty
                ? "  |  来源：游戏内配装" + (_gameOverlay.TalentCount > 0 ? $"（游戏专长 {_gameOverlay.TalentCount} 项）" : "")
                : "")
            + (OfflineCompanyStateService.LastLoadDegraded ? "  |  缓存浏览（只读）" : ""),
            11.5, "TextSecondary", vertical: VerticalAlignment.Center);
        Grid.SetColumn(summary, 0);
        grid.Children.Add(summary);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btns.Children.Add(LoadoutUi.ActionButton("保存", true, () =>
        {
            var v = CurrentVehicle;
            if (string.IsNullOrWhiteSpace(_vehId) || v is null) return;

            var skinLabel = v.Skins.FirstOrDefault(x => string.Equals(x.Token, _skin, StringComparison.OrdinalIgnoreCase))?.Label;
            var chLabel = v.ChassisDressings.FirstOrDefault(x => string.Equals(x.Token, _chassisDressing, StringComparison.OrdinalIgnoreCase))?.Label;
            var tuLabel = v.TurretDressings.FirstOrDefault(x => string.Equals(x.Token, _turretDressing, StringComparison.OrdinalIgnoreCase))?.Label;

            var selectedNodes = CurrentVariant?.SpecTree?.Nodes
                .Where(n => _specIdx.Contains(n.Index)).ToList();
            var gameWrite = GameLoadoutWriter.WriteVehicleAppearance(
                v.Id, CurrentVariant?.Asset, v.Faction,
                _skin, _chassisDressing, _turretDressing,
                v.Label, skinLabel, chLabel, tuLabel,
                specSelection: selectedNodes);

            _loadoutsWriteTicks = GameLoadoutService.GetLoadoutsLastWriteTicks();
            string message;
            if (gameWrite.Written)
            {
                _preferredVehicleKey = gameWrite.VehicleEntryKey ?? _preferredVehicleKey;
                _gameOverlay = GameLoadoutService.GetVehicleOverlay(v, _preferredVehicleKey);
                ApplySavedAppearanceTokens(v, _gameOverlay?.Tokens);
                InitVariantFromSaved(CurrentVariant, new HashSet<string>(
                    (_vehiclePresets.GetValueOrDefault(v.Id) ?? []).Select(x => x.ToLowerInvariant()),
                    StringComparer.OrdinalIgnoreCase));
                ApplyGameTalentsToSpecIdx(CurrentVariant);
                _vpSnapshot = AppearanceSnapshot();
                message = $"游戏配装存档已写入：{v.Label}（{string.Join("、", gameWrite.Applied)}）。";
                if (gameWrite.SkippedReasons.Count > 0)
                    message += "\n\n以下项目未写入：\n" + string.Join("\n", gameWrite.SkippedReasons);
                message += "\n\n下次启动游戏进对局部署该车即可看到新外观与专长。";
            }
            else
            {
                message = "游戏配装存档未写入：\n" + string.Join("\n", gameWrite.SkippedReasons);
            }
            RenderAll();
            MessageBox.Show(message, gameWrite.Written ? "保存成功" : "未写入存档",
                MessageBoxButton.OK, gameWrite.Written ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }));
        Grid.SetColumn(btns, 1);
        grid.Children.Add(btns);
        bar.Child = grid;
        Root.Children.Add(bar);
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
