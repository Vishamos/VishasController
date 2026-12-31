using VishasController.Net;

namespace VishasController.UI.Tabs;

/// <summary>덱 칸의 ⚙가 여는 곳(명세 16 §1.4)</summary>
public enum DeckTarget { Presets, Space, Scenes, Outfit, Character, Ui }

/// <summary>
/// 덱 탭(명세 16 §1·§2·§4·§6, 18 §3): 즐겨찾기한 프리셋·공간·OBS 장면·의상·무기, 지금 공간의 상호작용, UI 오브젝트를 바로 실행한다. 설정은 하지 않는다.
/// 값은 다른 탭과 같은 것을 받아 그리고, 누른 것은 이벤트로 넘긴다(각 탭의 ▶와 같은 길).
/// </summary>
public sealed class DeckTab : UserControl
{
    readonly Font _iconFont = new(ModuleRow.IconFontName.Value, Control.DefaultFont.SizeInPoints);
    readonly DeckCell _presetCell, _spaceCell, _sceneCell, _outfitCell, _weaponCell, _interactionCell, _uiCell;

    /// <summary>맨 위의 방송 줄(§6)</summary>
    public DeckBroadcastBar Broadcast { get; } = new();

    VishamosLink _link = VishamosLink.NotLinked;
    VishamosConfig? _config;   // 지금 연결에서 받은 마지막 config.get 답. 연결이 없어지면 null
    IReadOnlyList<VishamosCharacter>? _characters;
    IReadOnlyList<VishamosSpace>? _spaces;
    SpacePresetBook? _book;
    IReadOnlyList<VishamosObjectKind>? _kinds;   // 소품 종류 목록(명세 12 §4.10)
    IReadOnlyList<ColorPreset> _colorPresets = [];
    string _selectedColorId = "";   // 사용자 선택 값의 색 프리셋 id
    IReadOnlyList<PresetSetting> _presets = [];
    PresetSetting? _lastApplied;
    ObsLink _obsLink = ObsLink.Disconnected;
    IReadOnlyList<ObsSceneInfo> _scenes = [];
    string? _programUuid;
    IReadOnlyDictionary<string, ObsSceneSetting> _sceneSettings = new Dictionary<string, ObsSceneSetting>();
    DeckSettings _deck = new();

    /// <summary>config.get을 보내 달라는 요청(덱이 보일 때, 보이는 동안 연결이 생길 때, §1.10)</summary>
    public event Action? GetRequested;

    /// <summary>칸의 ⚙를 눌렀을 때</summary>
    public event Action<DeckTarget>? SettingsClicked;

    public event Action<PresetSetting>? PresetClicked;
    public event Action<string>? SpaceClicked;                 // 공간 줄: 공간 id
    public event Action<string, string>? SpacePresetClicked;   // 공간 id, 공간 프리셋 id(""은 원본)
    public event Action<string>? SceneClicked;                 // sceneUuid
    public event Action<string>? OutfitClicked;                // 의상 id
    public event Action<string>? ColorPresetClicked;           // 색 프리셋 id
    public event Action<string?, string?, bool>? WeaponClicked;   // 캐릭터 탭 무기 ▶와 같은 값
    public event Action<string?, string?>? InteractionClicked;    // uid, 상호작용 id. 둘 다 null이면 해제
    public event Action<string, bool>? FrontObjectToggled;        // UI 오브젝트 uid, 바꿀 on 값

    public DeckTab()
    {
        _presetCell = new DeckCell("프리셋", _iconFont, () => SettingsClicked?.Invoke(DeckTarget.Presets));
        _spaceCell = new DeckCell("공간", _iconFont, () => SettingsClicked?.Invoke(DeckTarget.Space));
        _sceneCell = new DeckCell("OBS 장면", _iconFont, () => SettingsClicked?.Invoke(DeckTarget.Scenes));
        _outfitCell = new DeckCell("의상", _iconFont, () => SettingsClicked?.Invoke(DeckTarget.Outfit));
        _weaponCell = new DeckCell("무기", _iconFont, () => SettingsClicked?.Invoke(DeckTarget.Character));
        _interactionCell = new DeckCell("상호작용", _iconFont, () => SettingsClicked?.Invoke(DeckTarget.Space));

        _uiCell = new DeckCell("UI", _iconFont, () => SettingsClicked?.Invoke(DeckTarget.Ui));

        // 왼쪽 프리셋 | 공간·장면 / 의상·무기 | 오른쪽 상호작용 / UI. 폭 1.3 : 1 : 1 : 1, 위아래 반반(§1.5)
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, Padding = new Padding(3) };
        foreach (var width in new[] { 1.3f, 1f, 1f, 1f }) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width / 4.3f * 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.Controls.Add(_presetCell, 0, 0);
        grid.SetRowSpan(_presetCell, 2);
        grid.Controls.Add(_spaceCell, 1, 0);
        grid.Controls.Add(_sceneCell, 2, 0);
        grid.Controls.Add(_outfitCell, 1, 1);
        grid.Controls.Add(_weaponCell, 2, 1);
        grid.Controls.Add(_interactionCell, 3, 0);
        grid.Controls.Add(_uiCell, 3, 1);
        Controls.Add(grid);
        Controls.Add(Broadcast);   // 나중에 넣은 것이 먼저 배치되어 맨 위에 온다

        VisibleChanged += (_, _) => { if (Visible) Reload(); };
        Redraw();
    }

    // ── 바깥에서 부르는 것 ──────────────────────────────────

    public void SetDeck(DeckSettings deck)
    {
        _deck = deck;
        Redraw();
    }

    public void SetLink(VishamosLink link)
    {
        if (link == _link) return;
        bool wasConnected = IsConnected;
        _link = link;
        if (!IsConnected) _config = null;
        Redraw();
        if (!wasConnected && IsConnected && Visible) Reload();
    }

    public void ApplyConfig(VishamosConfig config)
    {
        _config = config;
        Redraw();
    }

    public void SetCharacters(IReadOnlyList<VishamosCharacter>? characters)
    {
        _characters = characters;
        Redraw();
    }

    public void SetSpaces(IReadOnlyList<VishamosSpace>? spaces)
    {
        _spaces = spaces;
        Redraw();
    }

    public void SetBook(SpacePresetBook book) => _book = book;

    public void SetObjectKinds(IReadOnlyList<VishamosObjectKind>? kinds)
    {
        _kinds = kinds;
        Redraw();
    }

    public void SetColorPresets(IReadOnlyList<ColorPreset> presets, string selectedId)
    {
        _colorPresets = presets;
        _selectedColorId = selectedId;
        Redraw();
    }

    public void SetPresets(IReadOnlyList<PresetSetting> presets, PresetSetting? lastApplied)
    {
        _presets = presets;
        _lastApplied = lastApplied;
        Redraw();
    }

    public void SetObs(ObsLink link)
    {
        _obsLink = link;
        Redraw();
    }

    public void SetScenes(IReadOnlyList<ObsSceneInfo> scenes, string? programUuid, IReadOnlyDictionary<string, ObsSceneSetting> settings)
    {
        _scenes = scenes;
        _programUuid = programUuid;
        _sceneSettings = settings;
        Redraw();
    }

    /// <summary>받아 둔 값으로 칸을 맞춘다. 즐겨찾기나 공간 프리셋이 바뀌었을 때도 부른다. 바뀐 것이 없으면 다시 그리지 않는다</summary>
    public void Redraw()
    {
        DrawPresets();
        DrawSpaces();
        DrawScenes();
        DrawOutfits();
        DrawWeapons();
        DrawInteractions();
        DrawFrontObjects();
    }

    // ── 화면 ────────────────────────────────────────────────

    bool IsConnected => _link is VishamosLink.Connected or VishamosLink.Delay;

    void Reload()
    {
        if (IsConnected) GetRequested?.Invoke();
    }

    /// <summary>Vishamos 칸이 버튼을 보일 수 없으면 대신 보일 글자를 넣는다(§1.9)</summary>
    bool Ready(DeckCell cell, bool listReceived)
    {
        if (!IsConnected) cell.SetMessage("연결 안 됨");
        else if (_config == null || !listReceived) cell.SetMessage("불러오는 중");
        else return true;
        return false;
    }

    void DrawPresets() => _presetCell.SetItems(_presets.Where(p => p.Favorite)
        .Select(p => new DeckItem(p.Name, p == _lastApplied, () => PresetClicked?.Invoke(p))).ToList());

    void DrawSpaces()
    {
        if (!Ready(_spaceCell, _spaces != null)) return;
        var items = new List<DeckItem>();
        foreach (var space in _spaces!)
        {
            var id = space.Id;
            bool here = id == _config!.Space;
            var used = _book?.Current(id);
            if (_deck.Spaces.Contains(id))
                items.Add(new DeckItem(used == null ? id : $"{id} · {used.Name}", here, () => SpaceClicked?.Invoke(id)));
            if (_deck.SpaceOrigins.Contains(id))
                items.Add(new DeckItem($"{id} › 원본", here && used == null, () => SpacePresetClicked?.Invoke(id, "")));
            foreach (var p in (_book?.PresetsOf(id) ?? []).Where(p => p.Favorite))
                items.Add(new DeckItem($"{id} › {p.Name}", here && used?.Id == p.Id, () => SpacePresetClicked?.Invoke(id, p.Id)));
        }
        _spaceCell.SetItems(items);
    }

    void DrawScenes()
    {
        if (_obsLink != ObsLink.Connected)
        {
            _sceneCell.SetMessage("연결 안 됨");
            return;
        }
        _sceneCell.SetItems(_scenes
            .Where(s => _sceneSettings.TryGetValue(s.Uuid, out var set) && set.Favorite && set.Kind != ObsSceneKind.Watcher)
            .Select(s => new DeckItem(s.Name, s.Uuid == _programUuid, () => SceneClicked?.Invoke(s.Uuid))).ToList());
    }

    void DrawOutfits()
    {
        if (!Ready(_outfitCell, _characters != null)) return;
        var character = _config!.Character ?? "";
        var outfits = _characters!.FirstOrDefault(c => c.Id == character)?.Outfits ?? [];
        var shown = _colorPresets.Where(p => p.Character == character).ToList();
        // 지금 줄 판단은 의상 탭과 같다(명세 13 §3.4)
        var currentPreset = shown.FirstOrDefault(p => p.Id == _selectedColorId && p.Outfit == _config.Outfit);
        var items = new List<DeckItem>();
        foreach (var outfit in outfits)
        {
            if (DeckSettings.Has(_deck.Outfits, character, outfit))
                items.Add(new DeckItem($"{outfit} (원본)", currentPreset == null && _config.Outfit == outfit, () => OutfitClicked?.Invoke(outfit)));
            foreach (var p in shown.Where(p => p.Outfit == outfit && p.Favorite))
                items.Add(new DeckItem($"{outfit} · {p.Name}", p == currentPreset, () => ColorPresetClicked?.Invoke(p.Id)));
        }
        _outfitCell.SetItems(items);
    }

    void DrawWeapons()
    {
        if (!Ready(_weaponCell, _characters != null)) return;
        var items = new List<DeckItem>();
        if (_characters!.FirstOrDefault(c => c.Id == _config!.Character) is { } character)
        {
            var config = _config!;
            var curMain = config.Weapon;
            var curSub = config.SubWeapon;
            var mains = WeaponCombos.MainSets(character).Where(s => s.Weapon != null).ToList();
            // 지금 주무기가 보조무기를 들 수 없으면 보조무기 버튼은 비활성(명세 11 §1.4b)
            bool subAllowed = curMain == null || (mains.FirstOrDefault(s => s.Weapon == curMain)?.AllowSub ?? true);

            var main = new List<DeckItem>();
            if (DeckSettings.Has(_deck.Weapons, character.Id, ""))
                main.Add(new DeckItem("맨손", config.WeaponPresent && curMain == null, () => WeaponClicked?.Invoke(null, curSub, true)));
            foreach (var m in mains.Where(m => DeckSettings.Has(_deck.Weapons, character.Id, m.Weapon!)))
                main.Add(new DeckItem(m.Name, config.WeaponPresent && curMain == m.Weapon, () => WeaponClicked?.Invoke(m.Weapon, m.AllowSub ? curSub : null, true)));

            var sub = new List<DeckItem>();
            if (DeckSettings.Has(_deck.SubWeapons, character.Id, ""))
                sub.Add(new DeckItem("없음", config.SubWeaponPresent && curSub == null, () => WeaponClicked?.Invoke(curMain, null, false), subAllowed));
            foreach (var s in WeaponCombos.SubSets(character).Where(s => DeckSettings.Has(_deck.SubWeapons, character.Id, s.Weapon!)))
                sub.Add(new DeckItem(s.Name, config.SubWeaponPresent && curSub == s.Weapon, () => WeaponClicked?.Invoke(curMain, s.Weapon, false), subAllowed));

            if (main.Count > 0) items.AddRange([new DeckItem("주무기"), .. main]);
            if (sub.Count > 0) items.AddRange([new DeckItem("보조무기"), .. sub]);
        }
        _weaponCell.SetItems(items);
    }

    /// <summary>해제 버튼은 늘 두고, 그 아래에 지금 공간의 붙박이와 놓인 소품의 상호작용을 보인다(§4)</summary>
    void DrawInteractions()
    {
        var items = new List<DeckItem> { new("상호작용 해제", false, () => InteractionClicked?.Invoke(null, null), IsConnected) };
        if (!IsConnected) items.Add(new DeckItem("연결 안 됨", Dim: true));
        else if (_config == null || _spaces == null) items.Add(new DeckItem("불러오는 중", Dim: true));
        else
        {
            var fixedItems = new List<DeckItem>();
            foreach (var target in _spaces.FirstOrDefault(s => s.Id == _config.Space)?.Interactables ?? [])
            {
                var name = target.Uid.StartsWith('@') ? target.Uid[1..] : target.Uid;
                foreach (var action in target.Triggers) fixedItems.Add(Interaction(name, target.Uid, action));
            }

            // 지금 쓰는 공간 프리셋의 소품 중 켜진 것. 꺼진 것은 Vishamos가 거부한다. 원본이면 소품이 없다(§4.6)
            var objectItems = new List<DeckItem>();
            if (_config.Space is { } space && _book?.Current(space) is { } preset)
                for (var i = 0; i < preset.Objects.Count; i++)
                {
                    var o = preset.Objects[i];
                    if (!o.On) continue;
                    foreach (var action in _kinds?.FirstOrDefault(k => k.Id == o.Preset)?.Triggers ?? [])
                        objectItems.Add(Interaction(preset.ObjectName(i), o.Uid, action));
                }

            if (fixedItems.Count > 0) items.AddRange([new DeckItem("공간"), .. fixedItems]);
            if (objectItems.Count > 0) items.AddRange([new DeckItem("소품"), .. objectItems]);
            if (fixedItems.Count == 0 && objectItems.Count == 0) items.Add(new DeckItem("상호작용할 것 없음", Dim: true));
        }
        _interactionCell.SetItems(items);
    }

    /// <summary>UI 오브젝트마다 버튼 하나. 켜져 있으면 강조하고, 강조는 받은 답으로만 바꾼다(명세 18 §3)</summary>
    void DrawFrontObjects()
    {
        if (!Ready(_uiCell, true)) return;
        if (_config!.FrontObjects is not { } objects) _uiCell.SetMessage("지원 안 함");
        else if (objects.Count == 0) _uiCell.SetMessage("⚙에서 추가");
        else
        {
            var names = VishamosFrontObject.Names(objects);
            _uiCell.SetItems(objects.Select((o, i) => new DeckItem(names[i], o.On, () => FrontObjectToggled?.Invoke(o.Uid, !o.On))).ToList());
        }
    }

    DeckItem Interaction(string name, string uid, string action) => new($"{name} · {action}", false, () => InteractionClicked?.Invoke(uid, action));
}
