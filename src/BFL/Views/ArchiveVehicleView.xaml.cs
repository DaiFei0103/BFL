using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BFL.Models;
using BFL.Services;

namespace BFL.Views;

/// <summary>
/// 战地 5「载具档案」：原生复刻离线连队工作台的载具互斥配件 / 弹种 / 专长 / 涂装与出击。
/// 保存写 preset.txt 的 VP 行；出击另写 veh_deploy.txt（保留 pf_tank_ 外观涂装行不外发）。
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
    private string _search = "";
    private bool _onlyCurrentMap;
    private string _vehId = "";
    private string _variantId = "";
    private readonly Dictionary<string, string?> _slotSelections = new(StringComparer.Ordinal);
    private readonly HashSet<int> _specIdx = [];
    private string? _chassisDressing;
    private string? _turretDressing;
    private string? _skin;
    private bool _initialized;
    private string _vpSnapshot = "";
    private string _lastConflictSignature = "";
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    public ArchiveVehicleView()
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
        ReloadPresets();
        if (string.IsNullOrWhiteSpace(_vehId) || _state.Vehicles.All(v => v.Id != _vehId))
            _vehId = _state.Vehicles.FirstOrDefault()?.Id ?? "";
        SelectVehicle(_vehId);
    }

    private static string ReadVehicleSnapshot(string dataDir, string player, string vehId)
    {
        if (string.IsNullOrWhiteSpace(dataDir) || string.IsNullOrWhiteSpace(player) || string.IsNullOrWhiteSpace(vehId))
            return "";
        var (_, vehicles) = LoadoutPresetService.Read(dataDir);
        var toks = vehicles.GetValueOrDefault(player)?.GetValueOrDefault(vehId);
        return toks is null ? "" : string.Join(",", toks);
    }

    private void ReloadPresets()
    {
        var (_, vehicles) = LoadoutPresetService.Read(_dataDir);
        _vehiclePresets = vehicles.GetValueOrDefault(_playerName) ?? new(StringComparer.Ordinal);
        _vpSnapshot = _vehiclePresets.GetValueOrDefault(_vehId) is { } cur
            ? string.Join(",", cur) : "";
    }

    private bool IsDirty => !string.Equals(string.Join(",", BuildTokens()), _vpSnapshot, StringComparison.Ordinal);

    private bool ConfirmVehicleConflict()
    {
        var disk = ReadVehicleSnapshot(_dataDir, _playerName, _vehId);
        if (string.Equals(disk, _vpSnapshot, StringComparison.Ordinal)) return true;
        var adopt = MessageBox.Show(
            "preset.txt 中该载具配置已被外部修改。\n\n是 = 采用外部最新配置；\n否 = 用 BFL 当前草稿覆盖并保存。",
            "载具配置冲突", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (adopt != MessageBoxResult.Yes) return true;
        ReloadPresets();
        SelectVehicle(_vehId);
        _lastConflictSignature = "";
        return false;
    }

    private void CheckExternalChange()
    {
        if (!_initialized || _state is null || string.IsNullOrWhiteSpace(_dataDir)) return;
        var disk = ReadVehicleSnapshot(_dataDir, _playerName, _vehId);
        if (string.Equals(disk, _vpSnapshot, StringComparison.Ordinal)) return;
        if (!IsDirty)
        {
            ReloadPresets();
            SelectVehicle(_vehId);
            _lastConflictSignature = "";
            return;
        }
        if (disk == _lastConflictSignature) return;
        _lastConflictSignature = disk;
        var adopt = MessageBox.Show(
            "检测到 preset.txt 中该载具配置被外部修改，而 BFL 中也有未保存的改动。\n\n"
            + "是 = 采用外部最新配置；\n否 = 保留 BFL 草稿。",
            "载具配置冲突", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (adopt == MessageBoxResult.Yes)
        {
            ReloadPresets();
            SelectVehicle(_vehId);
        }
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
        ArchiveUi.AddTitle(Root, "载具连队 · 配装与出击", "本机离线连队目录只读探测");
        ArchiveUi.AddEmpty(Root, "未连接到离线连队工作台", OfflineCompanyStateService.DescribeUnavailable());
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(LoadoutUi.ActionButton("重新连接", true, () => Bind(_profile, _playerName, null)));
        Root.Children.Add(row);
    }

    private void RenderAll()
    {
        if (!_initialized || _state is null) return;
        Root.Children.Clear();
        ArchiveUi.AddTitle(Root, "载具连队 · 配装与出击",
            "当前玩家 " + _playerName + " · 保存写 preset.txt 的 VP 行，出击写 veh_deploy.txt");
        RenderFilterBar();

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.45, GridUnitType.Star) });
        var maxH = Math.Max(300, (Window.GetWindow(this)?.ActualHeight ?? 1000) - 620);
        var left = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = maxH,
            Content = BuildListPanel() };
        var right = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = maxH,
            Content = BuildEditorPanel() };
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
        row1.Children.Add(LoadoutUi.Seg("全部", _faction == "ALL", () => { _faction = "ALL"; RenderAll(); }));
        foreach (var f in _state.Vehicles.Select(v => (v.Faction, v.FactionZh)).Distinct())
            row1.Children.Add(LoadoutUi.Seg(f.FactionZh, _faction == f.Faction, () => { _faction = f.Faction; RenderAll(); }));
        row1.Children.Add(ArchiveUi.Text("分类", 11, "TextSecondary",
            vertical: VerticalAlignment.Center, margin: new Thickness(14, 0, 8, 0)));
        row1.Children.Add(LoadoutUi.Seg("全部", _category == "ALL", () => { _category = "ALL"; RenderAll(); }));
        foreach (var c in _state.Vehicles.Select(v => (v.Category, v.CategoryZh)).Distinct())
            row1.Children.Add(LoadoutUi.Seg(c.CategoryZh, _category == c.Category, () => { _category = c.Category; RenderAll(); }));
        stack.Children.Add(row1);

        var row2 = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var search = LoadoutUi.Search(_search, 260);
        search.TextChanged += (_, _) => { _search = search.Text; RenderListOnly(); };
        row2.Children.Add(search);
        var onlyMap = new CheckBox
        {
            Content = "仅看当前地图可用",
            IsChecked = _onlyCurrentMap,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.5,
        };
        onlyMap.SetResourceReference(ForegroundProperty, "TextPrimary");
        onlyMap.Checked += (_, _) => { _onlyCurrentMap = true; RenderListOnly(); };
        onlyMap.Unchecked += (_, _) => { _onlyCurrentMap = false; RenderListOnly(); };
        row2.Children.Add(onlyMap);
        stack.Children.Add(row2);
        bar.Child = stack;
        Root.Children.Add(bar);
    }

    private List<OfflineVehicleInfo> FilteredVehicles()
    {
        if (_state is null) return [];
        var q = _search.Trim();
        return _state.Vehicles.Where(v =>
            (_faction == "ALL" || v.Faction == _faction)
            && (_category == "ALL" || v.Category == _category)
            && (!_onlyCurrentMap || v.OnCurrentMap)
            && (string.IsNullOrWhiteSpace(q)
                || v.Label.Contains(q, StringComparison.OrdinalIgnoreCase)
                || v.Id.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(v => v.OnCurrentMap).ThenBy(v => v.Faction).ThenBy(v => v.Label).ToList();
    }

    private Border BuildListPanel()
    {
        var card = ArchiveUi.Card(14, 0);
        var stack = new StackPanel();
        var list = FilteredVehicles();
        ArchiveUi.SubHeader(stack, "载具列表", ArchiveUi.Text($"{list.Count} 辆", 11, "TextSecondary"));
        var host = new StackPanel { Name = "VehicleListHost" };
        FillVehicleList(host, list);
        stack.Children.Add(host);
        card.Child = stack;
        return card;
    }

    private void FillVehicleList(StackPanel host, List<OfflineVehicleInfo> list)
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
                Margin = new Thickness(0, 0, 0, 7),
                Cursor = Cursors.Hand,
            };
            row.SetResourceReference(Border.BackgroundProperty, selected ? "AccentSoft" : "CardBg");
            row.SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "CardBorder");
            row.BorderThickness = new Thickness(selected ? 1.4 : 1);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(LoadoutUi.Icon(v.ImageUrl, 76, 34, v.Category == "aircraft" ? "✈" : "🚜"));
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            var name = ArchiveUi.Text(v.Label, 12, selected ? "Accent" : "TextPrimary", bold: true);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            title.Children.Add(name);
            if (v.OnCurrentMap)
                title.Children.Add(ArchiveUi.Badge("本图", "Success", "CardBg", new Thickness(6, 0, 0, 0)));
            info.Children.Add(title);
            info.Children.Add(ArchiveUi.Text($"{v.FactionZh} · {v.CategoryZh}", 10.5, "TextSecondary",
                margin: new Thickness(0, 3, 0, 0)));
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);
            var savedN = _vehiclePresets.GetValueOrDefault(v.Id)?.Count ?? 0;
            if (savedN > 0)
            {
                var b = ArchiveUi.Badge($"已配 {savedN} 项", "CardBg", "TextSecondary",
                    new Thickness(6, 0, 0, 0));
                Grid.SetColumn(b, 2);
                grid.Children.Add(b);
            }
            row.Child = grid;
            row.MouseLeftButtonUp += (_, _) => SelectVehicle(v.Id);
            host.Children.Add(row);
        }
    }

    private void RenderListOnly()
    {
        var host = FindVisualChild<StackPanel>(Root, "VehicleListHost");
        if (host is not null) FillVehicleList(host, FilteredVehicles());
    }

    private void SelectVehicle(string vid)
    {
        _vehId = vid;
        var v = CurrentVehicle;
        if (v is null) { RenderAll(); return; }
        var saved = _vehiclePresets.GetValueOrDefault(vid) ?? [];
        var savedLower = new HashSet<string>(saved.Select(x => x.ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);

        var bestVar = v.Variants.FirstOrDefault();
        if (v.Variants.Count > 1 && saved.Count > 0)
        {
            var bestHits = -1;
            foreach (var vr in v.Variants)
            {
                var hits = vr.Slots.Count(sl => MatchItemInSlot(sl, savedLower) is not null);
                if (hits > bestHits) { bestHits = hits; bestVar = vr; }
            }
        }
        _variantId = bestVar?.Id ?? "";
        InitVariantFromSaved(bestVar, savedLower);

        _chassisDressing = v.ChassisDressings.FirstOrDefault(x => savedLower.Contains(x.Token.ToLowerInvariant()))?.Token
                           ?? v.ChassisDressings.FirstOrDefault(x => x.IsDefault)?.Token;
        _turretDressing = v.TurretDressings.FirstOrDefault(x => savedLower.Contains(x.Token.ToLowerInvariant()))?.Token
                          ?? v.TurretDressings.FirstOrDefault(x => x.IsDefault)?.Token;
        _skin = v.Skins.FirstOrDefault(x => savedLower.Contains(x.Token.ToLowerInvariant()))?.Token;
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
            ArchiveUi.AddEmpty(stack, "请选择左侧载具", "选择载具后可编辑互斥配件、弹种、专长与涂装。");
            card.Child = stack;
            return card;
        }
        ArchiveUi.SubHeader(stack, $"{v.Label}（{v.FactionZh} · {v.CategoryZh}）",
            ArchiveUi.Text(v.OnCurrentMap ? "当前地图可用" : "可提前保存预设", 11, "TextSecondary"));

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
                    InitVariantFromSaved(vr, new HashSet<string>(
                        (_vehiclePresets.GetValueOrDefault(v.Id) ?? []).Select(x => x.ToLowerInvariant()),
                        StringComparer.OrdinalIgnoreCase));
                    RenderAll();
                }));
            stack.Children.Add(varRow);
        }

        var vrCur = CurrentVariant;
        if (vrCur is null) { card.Child = stack; return card; }

        BuildVehicleSpecTree(stack, vrCur);
        BuildVehicleSlots(stack, vrCur);
        BuildDressings(stack, v);
        card.Child = stack;
        return card;
    }

    private void BuildVehicleSpecTree(StackPanel stack, OfflineVehicleVariant vr)
    {
        var tree = vr.SpecTree;
        if (tree is null || tree.Nodes.Count == 0) return;
        var box = LoadoutUi.SectionBox("官方载具专长树（同层互斥 · 选择后自动联动战斗槽位）",
            $"已选 {_specIdx.Count} / {tree.Tiers} 层", top: 0);
        var body = LoadoutUi.Body(box);
        for (var tier = 0; tier < tree.Tiers; tier++)
        {
            var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
            row.Children.Add(ArchiveUi.Text($"第 {tier + 1} 层", 10.5, "TextSecondary", bold: true,
                vertical: VerticalAlignment.Center, margin: new Thickness(0, 0, 8, 0)));
            foreach (var n in tree.Nodes.Where(n => n.Tier == tier).OrderBy(n => n.Col))
            {
                var locked = n.Parents.Count > 0 && !n.Parents.Any(_specIdx.Contains);
                row.Children.Add(LoadoutUi.Tile(n.Label, "", n.ImageUrl, _specIdx.Contains(n.Index),
                    () => ToggleVehicleSpec(vr, n), locked: locked,
                    tileWidth: 146, tileHeight: 58, iconWidth: 46, iconHeight: 26,
                    tooltip: n.Desc));
            }
            body.Children.Add(row);
        }
        stack.Children.Add(box);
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

    private void BuildVehicleSlots(StackPanel stack, OfflineVehicleVariant vr)
    {
        foreach (var sl in vr.Slots)
        {
            if (sl.Items.Count == 0) continue;
            var cur = _slotSelections.GetValueOrDefault(sl.Slot);
            var box = LoadoutUi.SectionBox($"{sl.Slot} · {sl.Title}",
                $"互斥单选 · 当前：{sl.Items.FirstOrDefault(x => x.Token == cur)?.Label ?? "未装备"}", top: 0);
            var body = LoadoutUi.Body(box);
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            if (sl.AllowNone)
                wrap.Children.Add(LoadoutUi.Tile("不装备 / 留空", "清空该槽位", null,
                    string.IsNullOrWhiteSpace(cur), () =>
                    {
                        _slotSelections[sl.Slot] = null;
                        AlignSpecSelection(vr);
                        RenderAll();
                    }, tileWidth: 116, tileHeight: 62, tooltip: "不装备"));
            foreach (var it in sl.Items)
            {
                wrap.Children.Add(LoadoutUi.Tile(it.Label, it.Desc, it.ImageUrl, cur == it.Token, () =>
                {
                    _slotSelections[sl.Slot] = cur == it.Token && sl.AllowNone ? null : it.Token;
                    AlignSpecSelection(vr);
                    RenderAll();
                }, tileWidth: 144, tileHeight: 70, iconWidth: 56, iconHeight: 28,
                    tooltip: string.IsNullOrWhiteSpace(it.Desc) ? it.Label : $"{it.Label}：{it.Desc}"));
            }
            body.Children.Add(wrap);
            stack.Children.Add(box);
        }
    }

    private void AlignSpecSelection(OfflineVehicleVariant vr)
    {
        if (vr.SpecTree is null) return;
        _specIdx.Clear();
        var active = new HashSet<string>(_slotSelections.Values.Where(x => x is not null)
            .Select(x => x!.ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
        foreach (var n in vr.SpecTree.Nodes)
            if (active.Contains(n.Token.ToLowerInvariant())) _specIdx.Add(n.Index);
    }

    private void BuildDressings(StackPanel stack, OfflineVehicleInfo v)
    {
        BuildDressingRow(stack, "车体装饰", v.ChassisDressings, _chassisDressing, t => _chassisDressing = t);
        BuildDressingRow(stack, "炮塔装饰", v.TurretDressings, _turretDressing, t => _turretDressing = t);
        BuildDressingRow(stack, "载具涂装", v.Skins, _skin, t => _skin = t);
    }

    private void BuildDressingRow(StackPanel stack, string title, List<OfflineVehicleDressing> items,
        string? current, System.Action<string?> setter)
    {
        if (items.Count == 0) return;
        var box = LoadoutUi.SectionBox(title, $"{items.Count} 款", top: 0);
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        if (title != "载具涂装")
            wrap.Children.Add(LoadoutUi.Tile("默认", "", null, string.IsNullOrWhiteSpace(current)
                || items.FirstOrDefault(x => x.Token == current)?.IsDefault == true,
                () => { setter(items.FirstOrDefault(x => x.IsDefault)?.Token); RenderAll(); },
                tileWidth: 96, tileHeight: 58, tooltip: "默认外观"));
        foreach (var it in items)
        {
            wrap.Children.Add(LoadoutUi.Tile(it.Label, "", it.ImageUrl, current == it.Token, () =>
            {
                setter(current == it.Token && !it.IsDefault ? null : it.Token);
                RenderAll();
            }, tileWidth: 104, tileHeight: 62, iconWidth: 66, iconHeight: 28, tooltip: it.Label));
        }
        LoadoutUi.Body(box).Children.Add(wrap);
        stack.Children.Add(box);
    }

    private void RenderActionBar()
    {
        var bar = ArchiveUi.Card(12, 0);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tokens = BuildTokens();
        var summary = ArchiveUi.Text(
            CurrentVehicle is null ? "未选择载具"
                : $"{CurrentVehicle.Label} · {tokens.Count} 项配件"
                  + (tokens.Count > 0 ? "：" + string.Join(" / ", tokens.Take(4)) + (tokens.Count > 4 ? " …" : "") : ""),
            11.5, "TextSecondary", vertical: VerticalAlignment.Center, wrap: TextWrapping.Wrap);
        Grid.SetColumn(summary, 0);
        grid.Children.Add(summary);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btns.Children.Add(LoadoutUi.ActionButton("备份 / 回退", false, () =>
            LoadoutBackupDialog.Show(Window.GetWindow(this), _dataDir, () =>
            {
                _state = OfflineCompanyStateService.Load(true);
                ReloadPresets();
                if (!string.IsNullOrWhiteSpace(_vehId)) SelectVehicle(_vehId);
            })));
        btns.Children.Add(LoadoutUi.ActionButton("清空该载具配置", false, () =>
        {
            if (string.IsNullOrWhiteSpace(_vehId) || !ConfirmVehicleConflict()) return;
            LoadoutPresetService.SaveVehicle(_dataDir, _playerName, _vehId, []);
            ReloadPresets();
            SelectVehicle(_vehId);
        }));
        btns.Children.Add(LoadoutUi.ActionButton("仅保存配置", false, () =>
        {
            if (string.IsNullOrWhiteSpace(_dataDir) || string.IsNullOrWhiteSpace(_vehId)) return;
            if (!ConfirmVehicleConflict()) return;
            LoadoutPresetService.SaveVehicle(_dataDir, _playerName, _vehId, BuildTokens());
            ReloadPresets();
            RenderAll();
        }));
        btns.Children.Add(LoadoutUi.ActionButton("带此配装出击", true, () =>
        {
            if (string.IsNullOrWhiteSpace(_dataDir) || string.IsNullOrWhiteSpace(_vehId)) return;
            if (!ConfirmVehicleConflict()) return;
            var combat = LoadoutPresetService.DeployVehicle(_dataDir, _playerName, _vehId, BuildTokens());
            _state = OfflineCompanyStateService.Load(true);
            ReloadPresets();
            RenderAll();
            MessageBox.Show($"已向游戏发送「{CurrentVehicle?.Label}」出击指令（挂载 {combat} 项战斗槽位）。"
                            + "进局步兵出生 1 次后在部署界面点击「带此配装出击载具」或聊天发 !veh 关键词。",
                "出击指令已写入", MessageBoxButton.OK, MessageBoxImage.Information);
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
