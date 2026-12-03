using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons;
using ECommons.Configuration;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.GameFunctions;
using ECommons.ImGuiMethods;
using Newtonsoft.Json.Linq;
using Splatoon;
using Splatoon.SplatoonScripting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace YaoTools;

public unsafe class P750_Ex_Enuo : SplatoonScript
{
  public override HashSet<uint>? ValidTerritories => null;
  private const uint EnuoTerritory = 1362;
  public override Metadata? Metadata => new(1, "YAO");

  private const string GrowsLayout = "Enuo: Naught Grows (4-stack)";
  private const string GrowsSingleLayout = "Enuo: Naught Grows (8-stack)";
  private const ushort GrowsTetherId = 430;
  private const float GrowsOrbDistance = 7f;
  private const float GrowsOrbHeight = 1.5f;
  private static readonly HashSet<uint> PureHealerJobs = [6, 24, 33];
  private static readonly HashSet<uint> BarrierHealerJobs = [28, 40];
  private const string OrbLayout = "Enuo: Gaze of the Void (Orbs)";
  private const string FanLayout = "Looming Shadow: Voidal Turbulence (Cones)";
  private const string VacuumLayout = "Void Vacuum: Silent Torrent";
  private const string FreezeLayout = "Enuo: Deep Freeze";
  private const string HolyLayout = "Enuo: Shrouded Holy";
  private const string DimensionLayout = "Enuo: Dimension Zero";
  private const string GazeLayout = "Enuo: Gaze of the Void";
  private const string WeightLayout = "Protective Shadow: Weight of Nothing";
  private static readonly HashSet<string> OwnLayouts = [OrbLayout, FanLayout, VacuumLayout, FreezeLayout, HolyLayout, DimensionLayout, GazeLayout, WeightLayout, TowerLayout, FanTargetLayout, MeltdownLayout, GrowsLayout, GrowsSingleLayout];
  private readonly Dictionary<(string, string), Element> elements = [];
  private const long ReloadIntervalMs = 1000;
  private long lastLoadedAt = long.MinValue;
  private const long CommonCheckIntervalMs = 1000;
  private long commonCheckedAt = long.MinValue / 2;
  private bool hasCommon;

  private static readonly Regex PositionTag = new(@"\{(!?)((?:MT|ST|H1|H2|D1|D2|D3|D4)(?:,(?:MT|ST|H1|H2|D1|D2|D3|D4))*)\}$");
  private static readonly Regex Digits = new(@"\d+(?=s|秒)");

  private enum Kind
  {
    Marker,
    Tether,
    Text,
    Spread,
  }

  private record Style(Kind Kind, string Key, bool IsMine, bool Filled);

  private record TextItem(string En, string Ja);

  private record Part(string Group, bool HasShape, bool IsSpread, bool IsTether, string TextKey);

  private enum Phase
  {
    One,
    Adds,
    Two,
  }

  private class Mechanic(string en, string ja, Phase phase)
  {
    public Phase Phase { get; } = phase;
    public string En { get; } = en;
    public string Ja { get; } = ja;
    public bool HasMarker { get; set; }
    public bool HasSpread { get; set; }
    public (string En, string Ja)? Tether { get; set; }
    public Dictionary<string, TextItem> Texts { get; } = [];
  }

  private static readonly Regex NamePrefix = new(@"^[^:：]+(: |：)");
  private static readonly Regex NameSuffix = new(@"( \([^()]*\)|（[^（）]*）)$");
  private static readonly string[] AddNames = ["Looming Shadow", "Protective Shadow", "Aggressive Shadow", "Soothing Shadow", "Shadow"];

  private const uint BeforeFillAlpha = 0x1a000000;
  private const string MeltdownLayout = "Enuo: Meltdown";
  private const uint EnuoNameId = 14749;
  private const uint HuntCastId = 49994;
  private const long HuntDurationMs = 15000;
  private long huntedAt = long.MinValue / 2;
  private const string FirstPhaseTwoLayout = "Enuo: Lightless World";

  private readonly Dictionary<(string, string), Style> styles = [];
  private readonly Dictionary<(string, string), string> texts = [];
  private readonly Dictionary<(string, string), Part> parts = [];
  private readonly Dictionary<string, string> layoutGroups = [];
  private readonly List<Mechanic> mechanics = [];

  public class Config : IEzConfig
  {
    public HashSet<string> Hidden = [];
  }
  private Config C => Controller.GetConfig<Config>();

  private static bool IsJapanese => Svc.Data.Language == ClientLanguage.Japanese;
  private static string T(string en, string ja) => IsJapanese ? ja : en;
  private static string ShortName(string name) => NameSuffix.Replace(NamePrefix.Replace(name, ""), "");

  private static (string En, string Ja) GroupName(string name, string japanese)
  {
    var en = ShortName(name);
    var ja = ShortName(japanese);
    var add = AddNames.FirstOrDefault(x => name.StartsWith($"{x}: "));
    if (add != null)
    {
      var addJa = japanese[..japanese.IndexOf('：')];
      if (name.Contains("Voidal Turbulence"))
      {
        var towers = name.Contains("Towers");
        en += towers ? " (Towers)" : " (Cones)";
        ja += towers ? "（塔踏み）" : "（扇範囲）";
      }
      return ($"{add}: {en}", $"{addJa}：{ja}");
    }
    return (en, ja);
  }

  public override void OnSetup()
  {
    styles.Clear();
    texts.Clear();
    parts.Clear();
    layoutGroups.Clear();
    mechanics.Clear();
    var phaseTwo = false;
    foreach (var code in LayoutCodes)
    {
      var json = JObject.Parse(code[code.IndexOf('{')..]);
      var name = (string)json["Name"]!;
      var (group, japanese) = GroupName(name, (string?)json["InternationalName"]?["Jp"] ?? name);
      phaseTwo |= name == FirstPhaseTwoLayout;
      var phase = AddNames.Any(x => name.StartsWith($"{x}: ")) ? Phase.Adds : phaseTwo ? Phase.Two : Phase.One;
      var mechanic = mechanics.FirstOrDefault(x => x.En == group);
      if (mechanic == null)
      {
        mechanic = new(group, japanese, phase);
        mechanics.Add(mechanic);
      }
      layoutGroups[name] = group;
      foreach (var e in json["ElementsL"]!) ReadElement(name, e, mechanic);
    }
    RegisterLayouts();
  }

  private void RegisterLayouts()
  {
    foreach (var code in LayoutCodes)
    {
      var name = (string)JObject.Parse(code[code.IndexOf('{')..])["Name"]!;
      Controller.TryRegisterLayoutFromCode(name, code, out _, true);
    }
    elements.Clear();
    lastLoadedAt = long.MinValue;
  }

  private void ReadElement(string layout, JToken e, Mechanic mechanic)
  {
    var name = (string?)e["Name"] ?? "";
    var color = (uint?)e["color"] ?? 0;
    var scale = (float?)e["overlayFScale"] ?? 1f;
    var radius = (float?)e["radius"] ?? 0.35f;
    var filled = (bool?)e["Filled"] ?? true;
    var text = (string?)e["overlayText"] ?? "";
    var marker = color switch
    {
      0xff2d12b2 => "Danger",
      0xffe040b0 => "Bait",
      0xff4e9b27 => "Stack",
      _ => "",
    };
    if (name.StartsWith("Circle+Text"))
    {
      var role = (color | 0xff000000) switch
      {
        0xff803a2d => "Tank",
        0xff246634 => "Healer",
        0xff282873 => "Dps",
        _ => "",
      };
      styles[(layout, name)] = new(Kind.Spread, role, scale > 2f, filled);
    }
    else if (marker != "")
    {
      styles[(layout, name)] = new(Kind.Marker, marker, false, filled);
    }
    else if (color == 0xff60f070)
    {
      styles[(layout, name)] = new(Kind.Tether, "Tether", false, filled);
    }
    else if (text != "" && radius == 0f && scale == 3f)
    {
      var background = (uint?)e["overlayBGColor"] ?? 0;
      var key = background switch
      {
        0xe6000080 => "TextWarn",
        0xe6246634 or 0xe64e9b27 => "TextStack",
        _ => "TextBasic",
      };
      styles[(layout, name)] = new(Kind.Text, key, false, filled);
      var japanese = (string?)e["overlayTextIntl"]?["Jp"] ?? text;
      var item = TextGroup(mechanic.En, new(Digits.Replace(text, "{0}"), Digits.Replace(japanese, "{0}")));
      var textKey = $"{mechanic.En}|{item.En}";
      mechanic.Texts[textKey] = item;
      texts[(layout, name)] = textKey;
    }
    ReadPart(layout, name, e, mechanic);
  }

  private static TextItem TextGroup(string mechanic, TextItem item) => mechanic switch
  {
    "Naught Grows" => new("4-stack / 8-stack", "4:4頭割り／8人頭割り"),
    "Deep Freeze" => new("Freeze starts / ends in {0}s", "氷結開始／終了まで{0}秒"),
    _ => item,
  };

  private void ReadPart(string layout, string name, JToken e, Mechanic mechanic)
  {
    var radius = (float?)e["radius"] ?? 0.35f;
    var thickness = (float?)e["thicc"] ?? 2f;
    var type = (int?)e["type"] ?? 0;
    var isLine = type == 2;
    var hasShape = (thickness > 0f && (radius > 0f || isLine || e["Donut"] != null || e["coneAngleMax"] != null)) || ((bool?)e["tether"] ?? false);
    var textKey = texts.GetValueOrDefault((layout, name), "");
    var isTether = ((bool?)e["tether"] ?? false) || (isLine && (uint?)e["color"] == 0xff60f070);
    var isSpread = !isTether && textKey == "" && (name.StartsWith("Circle+Text") || PositionTag.IsMatch(name));
    if (!hasShape && !isSpread && textKey == "") return;
    parts[(layout, name)] = new(mechanic.En, hasShape, isSpread, isTether, textKey);
    if (isTether) mechanic.Tether = TetherTarget(layout);
    else if (isSpread) mechanic.HasSpread = true;
    else if (hasShape) mechanic.HasMarker = true;
  }

  private static (string En, string Ja) TetherTarget(string layout) => layout switch
  {
    OrbLayout => ("orbs", "玉"),
    GrowsLayout or GrowsSingleLayout => ("stack target or orb", "頭割り対象者・玉"),
    "Enuo: Meltdown" => ("stack spot", "集合位置"),
    _ => ("spread position", "散開位置"),
  };

  private static uint ColorOf(string key, uint fallback)
  {
    try
    {
      var color = Svc.PluginInterface.GetIpcSubscriber<string, uint>("YaoTools.Color").InvokeFunc(key);
      return color == 0 ? fallback : color;
    }
    catch
    {
      return fallback;
    }
  }

  private static float NumberOf(string key, float fallback)
  {
    try
    {
      var value = Svc.PluginInterface.GetIpcSubscriber<string, float>("YaoTools.Number").InvokeFunc(key);
      return value == 0f && !key.EndsWith("Height") ? fallback : value;
    }
    catch
    {
      return fallback;
    }
  }

  private void ApplySettings()
  {
    var position = GetMyPosition();
    foreach (var (name, layout) in Controller.GetRegisteredLayouts())
    {
      layout.Enabled = !C.Hidden.Contains(layoutGroups.GetValueOrDefault(name, ""));
      foreach (var e in layout.ElementsL)
      {
        var m = PositionTag.Match(e.Name ?? "");
        if (m.Success)
        {
          var isMine = position != "" && m.Groups[2].Value.Split(',').Contains(position);
          e.Enabled = m.Groups[1].Value == "!" ? !isMine : isMine;
        }
        if (styles.TryGetValue((name, e.Name ?? ""), out var style)) ApplyStyle(e, style);
        if (parts.TryGetValue((name, e.Name ?? ""), out var part)) ApplyVisibility(e, part);
      }
    }
  }

  private static void ApplyStyle(Element e, Style style)
  {
    switch (style.Kind)
    {
      case Kind.Marker:
        var animated = e.castAnimation != default;
        var fill = ColorOf(style.Key, animated ? e.animationColor : e.originFillColor ?? ((e.color & 0x00ffffff) | ((uint)((e.fillIntensity ?? 0.3f) * 255f) << 24)));
        e.color = fill | 0xff000000;
        e.thicc = NumberOf("MarkerThickness", 3f);
        if (!style.Filled) break;
        e.overrideFillColor = true;
        e.fillIntensity = 1f;
        var before = animated ? (fill & 0x00ffffff) | BeforeFillAlpha : fill;
        e.originFillColor = before;
        e.endFillColor = before;
        if (animated) e.animationColor = fill;
        break;
      case Kind.Tether:
        e.color = ColorOf(style.Key, e.color);
        e.thicc = NumberOf("TetherThickness", 5f);
        break;
      case Kind.Text:
        e.overlayBGColor = ColorOf($"{style.Key}Bg", e.overlayBGColor);
        e.overlayTextColor = ColorOf($"{style.Key}Fg", e.overlayTextColor);
        e.overlayFScale = NumberOf("TextScale", 3f);
        e.overlayVOffset = NumberOf("TextHeight", 2.5f);
        break;
      case Kind.Spread:
        var prefix = style.IsMine ? "" : "Other";
        e.thicc = NumberOf($"{prefix}SpreadThickness", style.IsMine ? 5f : 3f);
        e.overlayFScale = NumberOf($"{prefix}SpreadTextScale", style.IsMine ? 2.5f : 1.5f);
        e.overlayVOffset = NumberOf($"{prefix}SpreadTextHeight", style.IsMine ? 1f : 0.5f);
        if (style.Key == "") break;
        var color = ColorOf($"{style.Key}Bg", e.color);
        if (!style.IsMine) color = (color & 0x00ffffff) | 0x99000000;
        e.color = color;
        e.overlayBGColor = color;
        e.overlayTextColor = ColorOf($"{style.Key}Fg", e.overlayTextColor);
        break;
    }
  }

  private void ApplyVisibility(Element e, Part part)
  {
    if (part.IsTether)
    {
      if (C.Hidden.Contains($"{part.Group}|tether") || C.Hidden.Contains($"{part.Group}|spread")) HideShape(e);
      return;
    }
    if (part.IsSpread && C.Hidden.Contains($"{part.Group}|spread"))
    {
      HideShape(e);
      HideText(e);
      return;
    }
    if (!part.IsSpread && part.HasShape && C.Hidden.Contains($"{part.Group}|marker")) HideShape(e);
    if (part.TextKey != "" && C.Hidden.Contains(part.TextKey)) HideText(e);
  }

  private static void HideShape(Element e)
  {
    e.color = 0;
    e.thicc = 0f;
    e.Filled = false;
    e.overrideFillColor = true;
    e.originFillColor = 0;
    e.endFillColor = 0;
    e.castAnimation = default;
    e.tether = false;
  }

  private static void HideText(Element e)
  {
    e.overlayText = "";
    e.overlayTextIntl = new();
    e.overlayTextColor = 0;
    e.overlayBGColor = 0;
  }

  public override void OnSettingsDraw()
  {
    if (!HasCommon()) ImGui.TextColored(new Vector4(1f, 0.3f, 0.3f, 1f), T("YaoTools Common is required. Install and enable it.", "YaoToolsのCommonが必要です。インストールして有効にしてください。"));
    var changed = false;
    if (ImGui.BeginTabBar("##phases"))
    {
      changed |= DrawPhaseTab(T("Phase 1", "フェーズ1"), Phase.One);
      changed |= DrawPhaseTab(T("Adds", "雑魚"), Phase.Adds);
      changed |= DrawPhaseTab(T("Phase 2", "フェーズ2"), Phase.Two);
      ImGui.EndTabBar();
    }
    if (changed) RegisterLayouts();
  }

  private bool DrawPhaseTab(string label, Phase phase)
  {
    if (!ImGui.BeginTabItem(label)) return false;
    var changed = false;
    foreach (var mechanic in mechanics.Where(x => x.Phase == phase))
    {
      ImGui.Separator();
      ImGui.PushID(mechanic.En);
      changed |= DrawShowCheckbox(T(mechanic.En, mechanic.Ja), mechanic.En);
      ImGui.Indent();
      changed |= DrawItems(mechanic);
      ImGui.Unindent();
      ImGui.PopID();
    }
    ImGui.Separator();
    ImGui.EndTabItem();
    return changed;
  }

  private bool DrawItems(Mechanic mechanic)
  {
    var changed = false;
    if (mechanic.HasMarker) changed |= DrawShowCheckbox(T("Show markers", "マーカーを表示"), $"{mechanic.En}|marker");
    if (mechanic.HasSpread)
    {
      var label = mechanic.Tether == null ? T("Show spread diagram", "散開図を表示") : T("Show spread diagram and tethers", "散開図とテザーを表示");
      changed |= DrawShowCheckbox(label, $"{mechanic.En}|spread");
    }
    else if (mechanic.Tether is { } tether)
    {
      changed |= DrawShowCheckbox(T($"Show tethers to the {tether.En}", $"{tether.Ja}へのテザーを表示"), $"{mechanic.En}|tether");
    }
    foreach (var (key, item) in mechanic.Texts) changed |= DrawShowCheckbox(TextLabel(item), key);
    return changed;
  }

  private static string TextLabel(TextItem item) => T($"Show text \"{item.En.Replace("{0}", "N")}\"", $"テキスト「{item.Ja.Replace("{0}", "〇")}」を表示");

  private bool DrawShowCheckbox(string label, string key)
  {
    var show = !C.Hidden.Contains(key);
    if (!ImGui.Checkbox($"{label}##{key}", ref show)) return false;
    if (show) C.Hidden.Remove(key);
    else C.Hidden.Add(key);
    return true;
  }

  private static void RequestHideBmr()
  {
    try
    {
      Svc.PluginInterface.GetIpcSubscriber<object>("YaoTools.HideBmr").InvokeAction();
    }
    catch
    {
    }
  }

  private const uint LoomingShadowNameId = 14752;
  private const uint VacuumDataId = 19908;
  private const uint ExplodeId = 50001;
  private static readonly uint[] DashIds = [49995, 49996, 49997];
  private const int VacuumSlots = 8;
  private readonly Dictionary<ulong, Vector3> vacuums = [];

  private const uint SmallOrbDataId = 19909;
  private const uint BigOrbDataId = 19910;
  private const ushort TetherLater = 406;
  private const ushort TetherFirst = 407;
  private static readonly Vector2 ArenaCenter = new(100f, 100f);
  private readonly Dictionary<ulong, int> orbOrder = [];
  private static readonly string[] OrbPairs = ["MT/ST", "D1/D2", "D3/D4", "H1/H2"];
  private static readonly string[] OrbMarks = ["①", "②"];

  private const uint HelperDataId = 9020;
  private const uint TowerCastId = 50013;
  private const int SlotCount = 8;
  private const double SlotStepDeg = 45;
  private const double SlotOffsetDeg = 22.5;

  private const uint FreezeCastId = 50044;
  private const int FreezeSlots = 4;
  private const uint HolyCastId = 50046;
  private const int HolySlots = 2;

  private const string TowerLayout = "Looming Shadow: Voidal Turbulence (Towers)";
  private const string FanTargetLayout = "Looming Shadow: Voidal Turbulence (Towers, fan target)";
  private const string FanMarkerPath = "vfx/lockon/eff/com_trg07_0a1.avfx";
  private readonly List<uint> fanTargets = [];
  private bool towersCasting = false;
  private const uint WeightCastId = 50021;
  private const float WeightLength = 100f;
  private const int WeightSlots = 4;
  private const uint DimensionIconId = 719;
  private const long DimensionTimeoutMs = 15000;
  private const uint GazeConeCastId = 50005;
  private const int GazeConeSlots = 10;
  private const int GazeVisibleCones = 7;
  private const float GazeBunchedSeconds = 0.1f;
  private bool gazeBunched;
  private uint dimensionTarget;
  private long dimensionMarkedAt;

  private bool HasCommon()
  {
    var now = Environment.TickCount64;
    if (now - commonCheckedAt < CommonCheckIntervalMs) return hasCommon;
    commonCheckedAt = now;
    try
    {
      Svc.PluginInterface.GetIpcSubscriber<string>("YaoTools.Position").InvokeFunc();
      hasCommon = true;
    }
    catch
    {
      hasCommon = false;
    }
    return hasCommon;
  }

  private void DisableLayouts()
  {
    foreach (var layout in Controller.GetRegisteredLayouts().Values) layout.Enabled = false;
    lastLoadedAt = long.MinValue;
  }

  private string GetMyPosition()
  {
    try
    {
      return Svc.PluginInterface.GetIpcSubscriber<string>("YaoTools.Position").InvokeFunc() ?? "";
    }
    catch
    {
      return "";
    }
  }

  private void LoadElements()
  {
    var now = Environment.TickCount64;
    if (elements.Count > 0 && lastLoadedAt != long.MinValue && now - lastLoadedAt < ReloadIntervalMs) return;
    lastLoadedAt = now;
    elements.Clear();
    ApplySettings();
    foreach (var (name, layout) in Controller.GetRegisteredLayouts())
    {
      if (!OwnLayouts.Contains(name)) continue;
      foreach (var e in layout.ElementsL) elements[(name, e.Name)] = e;
    }
  }

  private Element? Find(string layout, string name)
  {
    return elements.TryGetValue((layout, name), out var e) ? e : null;
  }

  private void SetTarget(string layout, string name, uint id)
  {
    var e = Find(layout, name);
    if (e != null) e.refActorObjectID = id;
  }

  private ushort GetOrbTether(IBattleNpc x)
  {
    var tethers = x.Struct()->Vfx.Tethers;
    for (var i = 0; i < tethers.Length; i++)
    {
      var id = tethers[i].Id;
      if (id == TetherLater || id == TetherFirst) return id;
    }
    return 0;
  }

  private void ComputeOrbOrder(List<(IBattleNpc Actor, bool First, bool Big)> orbs)
  {
    var result = new Dictionary<ulong, int>();
    foreach (var first in new[] { false, true })
    {
      var group = orbs.Where(o => o.First == first).ToList();
      if (group.Count == 0) continue;
      var big = group.Where(o => o.Big).ToList();
      if (big.Count != 1) return;
      double Angle(IBattleNpc a) => Math.Atan2(a.Position.X - ArenaCenter.X, a.Position.Z - ArenaCenter.Y);
      var start = Angle(big[0].Actor);
      double Key(IBattleNpc a)
      {
        if (a.GameObjectId == big[0].Actor.GameObjectId) return 0;
        var d = start - Angle(a);
        if (d < 0) d += 2 * Math.PI;
        return d;
      }
      foreach (var o in group)
      {
        result[o.Actor.GameObjectId] = group.Count(p => p.Actor.GameObjectId != o.Actor.GameObjectId && Key(p.Actor) < Key(o.Actor));
      }
    }
    foreach (var kv in result) orbOrder[kv.Key] = kv.Value;
  }

  private void UpdateOrbs()
  {
    var ids = new uint[OrbPairs.Length, OrbMarks.Length];
    var all = Svc.Objects.OfType<IBattleNpc>().Where(x => x.DataId == SmallOrbDataId || x.DataId == BigOrbDataId).ToList();
    if (all.Count == 0) orbOrder.Clear();
    var tethered = new List<(IBattleNpc Actor, bool First, bool Big)>();
    foreach (var x in all)
    {
      var tether = GetOrbTether(x);
      if (tether == 0) continue;
      tethered.Add((x, tether == TetherFirst, x.DataId == BigOrbDataId));
    }
    if ((tethered.Count == 8 || tethered.Count == 4) && tethered.Any(o => !orbOrder.ContainsKey(o.Actor.GameObjectId)))
    {
      if (tethered.Count == 8) orbOrder.Clear();
      ComputeOrbOrder(tethered);
    }
    foreach (var o in tethered)
    {
      if (!orbOrder.TryGetValue(o.Actor.GameObjectId, out var n) || n >= OrbPairs.Length) continue;
      ids[n, o.First ? 0 : 1] = o.Actor.EntityId;
    }
    for (var n = 0; n < OrbPairs.Length; n++)
    {
      var tag = OrbPairs[n].Replace('/', ',');
      for (var k = 0; k < OrbMarks.Length; k++)
      {
        var label = $"{OrbPairs[n]}{OrbMarks[k]}";
        SetTarget(OrbLayout, $"Text: {label}{{!{tag}}}", ids[n, k]);
        SetTarget(OrbLayout, $"Text: {label}{{{tag}}}", ids[n, k]);
        SetTarget(OrbLayout, $"Tether: {label}{{{tag}}}", k == 0 || ids[n, 0] == 0 ? ids[n, k] : 0);
      }
    }
  }

  private List<IPlayerCharacter> GetGrowsTargets()
  {
    var players = Svc.Objects.OfType<IPlayerCharacter>().ToList();
    var ids = new HashSet<uint>();
    foreach (var x in Svc.Objects.OfType<IBattleChara>())
    {
      var tethers = x.Struct()->Vfx.Tethers;
      for (var i = 0; i < tethers.Length; i++)
      {
        if (tethers[i].Id != GrowsTetherId) continue;
        ids.Add(x.EntityId);
        ids.Add(tethers[i].TargetId.ObjectId);
      }
    }
    return players.Where(x => ids.Contains(x.EntityId)).ToList();
  }

  private IPlayerCharacter? FindGrowsTarget(List<IPlayerCharacter> targets)
  {
    if (targets.Count == 1) return targets[0];
    var position = GetMyPosition();
    if (position == "" || targets.Count != 2) return null;
    var pure = targets.FirstOrDefault(x => PureHealerJobs.Contains(x.ClassJob.RowId));
    var barrier = targets.FirstOrDefault(x => BarrierHealerJobs.Contains(x.ClassJob.RowId));
    var h1 = pure ?? targets.FirstOrDefault(x => barrier != null && x.EntityId != barrier.EntityId);
    var h2 = barrier ?? targets.FirstOrDefault(x => pure != null && x.EntityId != pure.EntityId);
    var isFirstTeam = position is "MT" or "H1" or "D1" or "D3";
    return isFirstTeam ? h1 : h2;
  }

  private Vector3? FindGrowsOrb(IPlayerCharacter target)
  {
    var boss = Svc.Objects.OfType<IBattleNpc>().FirstOrDefault(x => x.NameId == EnuoNameId && x.IsTargetable);
    if (boss == null) return null;
    var direction = new Vector2(target.Position.X - boss.Position.X, target.Position.Z - boss.Position.Z);
    if (direction == Vector2.Zero) return null;
    var offset = Vector2.Normalize(direction) * GrowsOrbDistance;
    return target.Position + new Vector3(offset.X, GrowsOrbHeight, offset.Y);
  }

  private void UpdateGrows()
  {
    var isTank = BasePlayer.ClassJob.Value.GetJob().IsTank();
    var targets = GetGrowsTargets();
    var target = targets.Any(x => x.EntityId == BasePlayer.EntityId) ? null : FindGrowsTarget(targets);
    var single = targets.Count == 1;
    SetTarget(GrowsLayout, "Tether: Healer", !isTank && !single ? target?.EntityId ?? 0 : 0);
    SetTarget(GrowsSingleLayout, "Tether: Target", !isTank && single ? target?.EntityId ?? 0 : 0);
    var orb = isTank && target != null ? FindGrowsOrb(target) : null;
    foreach (var layout in new[] { GrowsLayout, GrowsSingleLayout })
    {
      var e = Find(layout, "Tether: Orb");
      if (e == null) continue;
      if (orb != null) e.SetRefPosition(orb.Value);
      e.Enabled = orb != null && (layout == GrowsSingleLayout) == single;
    }
  }

  public override void OnVFXSpawn(uint target, string vfxPath)
  {
    if (vfxPath == FanMarkerPath && !fanTargets.Contains(target)) fanTargets.Add(target);
  }

  public override void OnActorControl(uint sourceId, uint command, uint p1, uint p2, uint p3, uint p4, uint p5, uint p6, uint p7, uint p8, ulong targetId, byte replaying)
  {
    if (command != 34) return;
    if (p1 == DimensionIconId)
    {
      dimensionTarget = p2;
      dimensionMarkedAt = Environment.TickCount64;
    }
  }

  private static int GetSlot(Vector3 pos)
  {
    var deg = Math.Atan2(pos.X - ArenaCenter.X, ArenaCenter.Y - pos.Z) * 180 / Math.PI;
    var slot = (int)Math.Round((deg - SlotOffsetDeg) / SlotStepDeg);
    return ((slot % SlotCount) + SlotCount) % SlotCount;
  }

  private static T? PickByPosition<T>(List<T> clockwise, string position)
  {
    var n = clockwise.Count;
    if (n < 2) return default;
    return position switch
    {
      "MT" or "D1" => clockwise[0],
      "ST" or "D2" => clockwise[1],
      "H1" or "D3" => clockwise[n - 2],
      "H2" or "D4" => clockwise[n - 1],
      _ => default,
    };
  }

  public override void OnReset()
  {
    vacuums.Clear();
    fanTargets.Clear();
    towersCasting = false;
    gazeBunched = false;
    dimensionTarget = 0;
    huntedAt = long.MinValue / 2;
  }

  private Vector3? FindDropSpot(List<IBattleNpc> towers)
  {
    if (towers.Count == 0) return null;
    var used = towers.Select(t => GetSlot(t.Position)).ToHashSet();
    var free = Enumerable.Range(0, SlotCount).Where(k => !used.Contains(k)).Select(k => (int?)k).ToList();
    var slot = PickByPosition(free, GetMyPosition());
    if (slot == null) return null;
    var rad = (SlotOffsetDeg + SlotStepDeg * slot.Value) * Math.PI / 180;
    var radius = towers.Average(t => Vector2.Distance(new Vector2(t.Position.X, t.Position.Z), ArenaCenter));
    var spot = new Vector3(
      ArenaCenter.X + (float)(Math.Sin(rad) * radius),
      BasePlayer.Position.Y,
      ArenaCenter.Y - (float)(Math.Cos(rad) * radius));
    return MoveToTargetCircle(spot);
  }

  private static Vector3 MoveToTargetCircle(Vector3 spot)
  {
    var boss = Svc.Objects.OfType<IBattleNpc>().FirstOrDefault(x => x.NameId == LoomingShadowNameId && x.IsTargetable);
    if (boss == null) return spot;
    var direction = new Vector2(spot.X - boss.Position.X, spot.Z - boss.Position.Z);
    if (direction == Vector2.Zero) return spot;
    var offset = Vector2.Normalize(direction) * boss.HitboxRadius;
    return new Vector3(boss.Position.X + offset.X, spot.Y, boss.Position.Z + offset.Y);
  }

  private void UpdateAdds()
  {
    var towers = Svc.Objects.OfType<IBattleNpc>().Where(x => x.DataId == HelperDataId && x.IsCasting && x.CastActionId == TowerCastId).ToList();
    if (towersCasting && towers.Count == 0) fanTargets.Clear();
    towersCasting = towers.Count > 0;
    UpdateFanTargets();
    var spot = FindDropSpot(towers);
    foreach (var name in new[] { "[Drop spot]", "Circle: Safe spot", "Tether: Safe spot" })
    {
      var e = Find(FanLayout, name);
      if (e == null) continue;
      if (spot != null) e.SetRefPosition(spot.Value);
      e.Enabled = spot != null;
    }
  }

  private void UpdateFanTargets()
  {
    var me = BasePlayer.EntityId;
    var mine = fanTargets.Contains(me) ? me : 0;
    var captures = Controller.GetRegisteredLayouts().TryGetValue(FanLayout, out var layout)
      ? layout.ElementsL.Where(e => e.Name == "[Fan target]").ToList()
      : [];
    for (var i = 0; i < captures.Count; i++) captures[i].refActorObjectID = i < fanTargets.Count ? fanTargets[i] : 0;
    SetTarget(FanLayout, "Text: Fan", mine);
    SetTarget(FanLayout, "(Fan marker on me)", mine);
    SetTarget(FanTargetLayout, "(Fan marker on me)", mine);
    SetTarget(TowerLayout, "(Fan marker on someone)", fanTargets.FirstOrDefault());
    SetTarget(TowerLayout, "(No fan marker on me)", mine);
  }

  private void UpdateMeltdown()
  {
    var now = Environment.TickCount64;
    if (Svc.Objects.OfType<IBattleNpc>().Any(x => x.NameId == EnuoNameId && x.IsCasting && x.CastActionId == HuntCastId)) huntedAt = now;
    SetTarget(MeltdownLayout, "(14749>49994)", now - huntedAt < HuntDurationMs ? BasePlayer.EntityId : 0);
  }

  private void UpdateGaze()
  {
    var cones = Svc.Objects.OfType<IBattleNpc>().Where(x => x.DataId == HelperDataId && x.IsCasting && x.CastActionId == GazeConeCastId).OrderByDescending(x => x.CurrentCastTime).ToList();
    if (cones.Count == 0) gazeBunched = false;
    if (cones.Zip(cones.Skip(1)).Any(x => x.First.CurrentCastTime - x.Second.CurrentCastTime < GazeBunchedSeconds)) gazeBunched = true;
    var count = Math.Min(cones.Count, gazeBunched ? GazeConeSlots : GazeVisibleCones);
    for (var i = 0; i < GazeConeSlots; i++) SetTarget(GazeLayout, $"Cone {i + 1}", i < count ? cones[i].EntityId : 0);
  }

  private void UpdateDimension()
  {
    if (Environment.TickCount64 - dimensionMarkedAt > DimensionTimeoutMs) dimensionTarget = 0;
    SetTarget(DimensionLayout, "[Stack target]", dimensionTarget);
    SetTarget(DimensionLayout, "Text: Stack", dimensionTarget);
  }

  private void UpdateVacuums()
  {
    var alive = new HashSet<ulong>();
    foreach (var x in Svc.Objects.OfType<IBattleNpc>())
    {
      if (x.DataId != VacuumDataId) continue;
      alive.Add(x.GameObjectId);
      if (!x.IsCasting) continue;
      if (DashIds.Contains(x.CastActionId))
      {
        var info = x.Struct()->GetCastInfo();
        if (info == null) continue;
        vacuums[x.GameObjectId] = info->TargetLocation;
      }
      else if (x.CastActionId == ExplodeId)
      {
        vacuums.Remove(x.GameObjectId);
      }
    }
    foreach (var k in vacuums.Where(kv => !alive.Contains(kv.Key)).Select(kv => kv.Key).ToList()) vacuums.Remove(k);
    var list = vacuums.Values.ToList();
    for (var i = 0; i < VacuumSlots; i++)
    {
      var e = Find(VacuumLayout, $"Circle {i + 1}");
      if (e == null) continue;
      if (i < list.Count) e.SetRefPosition(list[i]);
      e.Enabled = i < list.Count;
    }
  }

  private void UpdateFreeze()
  {
    var casts = Svc.Objects.OfType<IBattleNpc>().Where(x => x.DataId == HelperDataId && x.IsCasting && x.CastActionId == FreezeCastId).ToList();
    var targets = casts.Select(x => Svc.Objects.FirstOrDefault(o => o.GameObjectId == x.CastTargetObjectId)?.EntityId ?? 0u).Where(id => id != 0).Distinct().Take(FreezeSlots).ToList();
    for (var i = 0; i < FreezeSlots; i++) SetTarget(FreezeLayout, $"Circle: Target {i + 1}", i < targets.Count ? targets[i] : 0);
  }

  private void UpdateHoly()
  {
    var casts = Svc.Objects.OfType<IBattleNpc>().Where(x => x.DataId == HelperDataId && x.IsCasting && x.CastActionId == HolyCastId).ToList();
    var targets = casts.Select(x => Svc.Objects.FirstOrDefault(o => o.GameObjectId == x.CastTargetObjectId)?.EntityId ?? 0u).Where(id => id != 0).Distinct().Take(HolySlots).ToList();
    for (var i = 0; i < HolySlots; i++)
    {
      var id = i < targets.Count ? targets[i] : 0;
      SetTarget(HolyLayout, $"Circle: Target {i + 1}", id);
      SetTarget(HolyLayout, $"Text: 4-stack {i + 1}", id);
    }
  }

  private void UpdateWeight()
  {
    var casts = Svc.Objects.OfType<IBattleNpc>().Where(x => x.DataId == HelperDataId && x.IsCasting && x.CastActionId == WeightCastId).ToList();
    for (var i = 0; i < WeightSlots; i++)
    {
      var e = Find(WeightLayout, $"Line {i + 1}");
      if (e == null) continue;
      e.Enabled = false;
      if (i >= casts.Count) continue;
      var cast = casts[i];
      var target = Svc.Objects.FirstOrDefault(o => o.GameObjectId == cast.CastTargetObjectId);
      if (target == null) continue;
      var direction = new Vector2(target.Position.X - cast.Position.X, target.Position.Z - cast.Position.Z);
      if (direction == Vector2.Zero) continue;
      var offset = Vector2.Normalize(direction) * WeightLength;
      e.SetRefPosition(cast.Position);
      e.SetOffPosition(cast.Position + new Vector3(offset.X, 0f, offset.Y));
      e.Enabled = true;
    }
  }

  public override void OnUpdate()
  {
    if (Svc.ClientState.TerritoryType != EnuoTerritory) return;
    if (BasePlayer == null) return;
    try
    {
      if (!HasCommon())
      {
        DisableLayouts();
        return;
      }
      RequestHideBmr();
      LoadElements();
      UpdateOrbs();
      UpdateGrows();
      UpdateAdds();
      UpdateVacuums();
      UpdateFreeze();
      UpdateHoly();
      UpdateDimension();
      UpdateMeltdown();
      UpdateGaze();
      UpdateWeight();
    }
    catch (Exception e)
    {
      e.Log();
    }
  }

  private static readonly string[] LayoutCodes =
  [
    """~Lv2~{"Name":"Enuo: Meteorain","ZoneLockH":[1362],"ElementsL":[{"Name":"(14749>50049)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50049],"onlyVisible":true,"Conditional":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3862115123,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Raidwide","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"全体攻撃"}}],"InternationalName":{"Jp":"エヌオー：メテオレイン"}}""",
    """~Lv2~{"Name":"Enuo: Naught Grows (4-stack)","ZoneLockH":[1362],"ElementsL":[{"Name":"(19447)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":19447,"refActorComparisonType":3,"Conditional":true,"IsCapturing":true},{"Name":"[6m behind]","type":1,"offY":-6,"radius":0,"Filled":false,"thicc":0,"refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"includeRotation":true,"onlyVisible":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":430,"RotationOverride":true,"RotationOverrideFaceMode":true,"RotationOverrideFaceModePlaceholders":["<tethered>"],"IsCapturing":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3861145140,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"4-stack","refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"onlyVisible":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":430,"overlayTextIntl":{"Jp":"4:4頭割り"}},{"Name":"Tether: Healer","type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true,"tether":true},{"Name":"Tether: Orb","type":0,"refX":0,"refY":0,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Line","type":2,"radius":3,"color":4283341607,"Filled":true,"fillIntensity":0.3,"thicc":3,"UsePlaceholderAsRefPosition":true,"PlaceholdersRefPosition":["<element:(19447)>"],"UsePlaceholderAsOffPosition":true,"PlaceholdersOffPosition":["<element:[6m behind]>"],"PairingMode":1}],"InternationalName":{"Jp":"エヌオー：無の肥大（4:4頭割り）"}}""",
    """~Lv2~{"Name":"Enuo: Naught Grows (8-stack)","ZoneLockH":[1362],"ElementsL":[{"Name":"(19450)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":19450,"refActorComparisonType":3,"Conditional":true,"IsCapturing":true},{"Name":"[6m behind]","type":1,"offY":-6,"radius":0,"Filled":false,"thicc":0,"refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"includeRotation":true,"onlyVisible":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":430,"RotationOverride":true,"RotationOverrideFaceMode":true,"RotationOverrideFaceModePlaceholders":["<tethered>"],"IsCapturing":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3861145140,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"8-stack","refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"onlyVisible":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":430,"overlayTextIntl":{"Jp":"8人頭割り"}},{"Name":"Tether: Target","type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true,"tether":true},{"Name":"Tether: Orb","type":0,"refX":0,"refY":0,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Line","type":2,"radius":3,"color":4283341607,"Filled":true,"fillIntensity":0.3,"thicc":3,"UsePlaceholderAsRefPosition":true,"PlaceholdersRefPosition":["<element:(19450)>"],"UsePlaceholderAsOffPosition":true,"PlaceholdersOffPosition":["<element:[6m behind]>"],"PairingMode":1}],"InternationalName":{"Jp":"エヌオー：無の肥大（8人頭割り）"}}""",
    """~Lv2~{"Name":"Yawning Void: Naught Grows","ZoneLockH":[1362],"ElementsL":[{"Name":"Circle","type":1,"radius":40,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorNPCNameID":14750,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[49977]},{"Name":"Donut","type":1,"radius":40,"Donut":20,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorNPCNameID":14750,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[49978]},{"Name":"Circle (Boss)","type":1,"radius":12,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[49979]},{"Name":"Donut (Boss)","type":1,"radius":6,"Donut":14,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[49980]}],"InternationalName":{"Jp":"無の大渦：無の肥大"}}""",
    """~Lv2~{"Name":"Yawning Void: Naught Wakes","ZoneLockH":[1362],"ElementsL":[{"Name":"Line","type":3,"offY":80,"radius":8,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"includeRotation":true,"UseCastRotation":true,"refActorDataID":19906,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[49985]},{"Name":"Line (Left)","type":3,"offY":80,"radius":6,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"includeRotation":true,"UseCastRotation":true,"refActorDataID":19907,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[49986],"refX":-14,"offX":-14},{"Name":"Line (Right)","type":3,"offY":80,"radius":6,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"includeRotation":true,"UseCastRotation":true,"refActorDataID":19907,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[49986],"refX":14,"offX":14},{"Name":"Line (Left)","type":3,"offY":80,"radius":6,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"includeRotation":true,"UseCastRotation":true,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[49987],"refX":-14,"offX":-14},{"Name":"Line (Right)","type":3,"offY":80,"radius":6,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"includeRotation":true,"UseCastRotation":true,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[49987],"refX":14,"offX":14}],"InternationalName":{"Jp":"無の大渦：無の活性"}}""",
    """~Lv2~{"Name":"Void Vacuum: Silent Torrent","ZoneLockH":[1362],"ElementsL":[{"Name":"Circle 1","Enabled":false,"type":0,"refX":0,"refY":0,"radius":7,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3},{"Name":"Circle 2","Enabled":false,"type":0,"refX":0,"refY":0,"radius":7,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3},{"Name":"Circle 3","Enabled":false,"type":0,"refX":0,"refY":0,"radius":7,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3},{"Name":"Circle 4","Enabled":false,"type":0,"refX":0,"refY":0,"radius":7,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3},{"Name":"Circle 5","Enabled":false,"type":0,"refX":0,"refY":0,"radius":7,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3},{"Name":"Circle 6","Enabled":false,"type":0,"refX":0,"refY":0,"radius":7,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3},{"Name":"Circle 7","Enabled":false,"type":0,"refX":0,"refY":0,"radius":7,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3},{"Name":"Circle 8","Enabled":false,"type":0,"refX":0,"refY":0,"radius":7,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3},{"Name":"Circle","type":1,"radius":7,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"castAnimation":3,"animationColor":2150437554,"refActorDataID":19908,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50001],"onlyVisible":true},{"Name":"Donut Sector","type":4,"radius":17,"Donut":2,"coneAngleMin":-10,"coneAngleMax":10,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[49998],"includeRotation":true},{"Name":"Donut Sector","type":4,"radius":17,"Donut":2,"coneAngleMin":-20,"coneAngleMax":20,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[49999],"includeRotation":true},{"Name":"Donut Sector","type":4,"radius":17,"Donut":2,"coneAngleMin":-30,"coneAngleMax":30,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50000],"includeRotation":true}],"InternationalName":{"Jp":"無の渦：奔流"}}""",
    """~Lv2~{"Name":"Enuo: Meltdown","ZoneLockH":[1362],"ConditionalAnd":true,"ElementsL":[{"Name":"(14749>50040)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50040],"onlyVisible":true,"Conditional":true},{"Name":"(14749>49994)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"Conditional":true,"ConditionalInvert":true,"refActorObjectID":0},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3862115123,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Gather at center","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"LimitDistance":true,"DistanceSourceX":100,"DistanceSourceY":100,"DistanceMin":2,"DistanceMax":100,"Conditional":true,"overlayTextIntl":{"Jp":"中央に集合"}},{"Name":"Line","type":2,"offX":100,"offY":100,"radius":0,"color":4284543088,"fillIntensity":0,"thicc":5,"UsePlaceholderAsRefPosition":true,"PlaceholdersRefPosition":["<me>"]}],"InternationalName":{"Jp":"エヌオー：メルトダウン"}}""",
    """~Lv2~{"Name":"Enuo: Meltdown (Heat)","ZoneLockH":[1362],"ElementsL":[{"Name":"Text 5s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Heat ends in 5s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[4562],"refActorUseBuffTime":true,"refActorBuffTimeMin":4,"refActorBuffTimeMax":5,"overlayTextIntl":{"Jp":"ヒート終了まで5秒"}},{"Name":"Text 4s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Heat ends in 4s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[4562],"refActorUseBuffTime":true,"refActorBuffTimeMin":3,"refActorBuffTimeMax":4,"overlayTextIntl":{"Jp":"ヒート終了まで4秒"}},{"Name":"Text 3s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Heat ends in 3s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[4562],"refActorUseBuffTime":true,"refActorBuffTimeMin":2,"refActorBuffTimeMax":3,"overlayTextIntl":{"Jp":"ヒート終了まで3秒"}},{"Name":"Text 2s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Heat ends in 2s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[4562],"refActorUseBuffTime":true,"refActorBuffTimeMin":1,"refActorBuffTimeMax":2,"overlayTextIntl":{"Jp":"ヒート終了まで2秒"}},{"Name":"Text 1s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Heat ends in 1s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[4562],"refActorUseBuffTime":true,"refActorBuffTimeMin":0,"refActorBuffTimeMax":1,"overlayTextIntl":{"Jp":"ヒート終了まで1秒"}}],"InternationalName":{"Jp":"エヌオー：メルトダウン（ヒート）"}}""",
    """~Lv2~{"Name":"Enuo: Meltdown (Preview)","ZoneLockH":[1362],"ElementsL":[{"Name":"Circle","type":1,"radius":5,"color":4292886704,"Filled":false,"thicc":3,"refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"onlyVisible":true}],"InternationalName":{"Jp":"エヌオー：メルトダウン（予兆）"},"DCond":5,"UseTriggers":true,"Triggers":[{"Type":2,"Duration":7.0,"Match":"14749>50040"},{"Type":3,"Match":"ActionEffect|50040|19905|","MatchDelay":1.2}]}""",
    """~Lv2~{"Name":"Enuo: Meltdown (Impact)","ZoneLockH":[1362],"DCond":5,"UseTriggers":true,"Freezing":true,"FreezeFor":4.3,"IntervalBetweenFreezes":5.0,"Triggers":[{"Type":2,"Duration":1.0,"Match":"ActionEffect|50040|19905|","MatchDelay":1.2}],"ElementsL":[{"Name":"Circle","type":1,"radius":5,"color":4292886704,"Filled":false,"thicc":3,"refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"onlyVisible":true}],"InternationalName":{"Jp":"エヌオー：メルトダウン（着弾）"}}""",
    """~Lv2~{"Name":"Enuo: Meltdown (Spread)","ZoneLockH":[1362],"ElementsL":[{"Name":"(14749>50042)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50042],"onlyVisible":false,"Conditional":true},{"Name":"[heat]","type":1,"radius":0,"Filled":false,"thicc":0,"refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[4562],"Conditional":true},{"Name":"Circle+Text: MT{MT}","Enabled":false,"type":0,"refX":100,"refY":93,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT","color":4286593581,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4286593581,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: MT{!MT}","type":0,"refX":100,"refY":93,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT","color":2575317549,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2575317549,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: ST{ST}","Enabled":false,"type":0,"refX":100,"refY":111.3,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST","color":4286593581,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4286593581,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: ST{!ST}","type":0,"refX":100,"refY":111.3,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST","color":2575317549,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2575317549,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: H1{H1}","Enabled":false,"type":0,"refX":88.7,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H1","color":4280575540,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280575540,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: H1{!H1}","type":0,"refX":88.7,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H1","color":2569299508,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2569299508,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: H2{H2}","Enabled":false,"type":0,"refX":111.3,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H2","color":4280575540,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280575540,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: H2{!H2}","type":0,"refX":111.3,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H2","color":2569299508,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2569299508,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: D1{D1}","Enabled":false,"type":0,"refX":95,"refY":105,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"D1","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: D1{!D1}","type":0,"refX":95,"refY":105,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"D1","color":2569545843,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2569545843,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: D2{D2}","Enabled":false,"type":0,"refX":105,"refY":105,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"D2","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: D2{!D2}","type":0,"refX":105,"refY":105,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"D2","color":2569545843,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2569545843,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: D3{D3}","Enabled":false,"type":0,"refX":92,"refY":92,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"D3","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: D3{!D3}","type":0,"refX":92,"refY":92,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"D3","color":2569545843,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2569545843,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: D4{D4}","Enabled":false,"type":0,"refX":108,"refY":92,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"D4","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: D4{!D4}","type":0,"refX":108,"refY":92,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"D4","color":2569545843,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2569545843,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Tether: MT{MT}","Enabled":false,"type":0,"refX":100,"refY":93,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: ST{ST}","Enabled":false,"type":0,"refX":100,"refY":111.3,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: H1{H1}","Enabled":false,"type":0,"refX":88.7,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: H2{H2}","Enabled":false,"type":0,"refX":111.3,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: D1{D1}","Enabled":false,"type":0,"refX":95,"refY":105,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: D2{D2}","Enabled":false,"type":0,"refX":105,"refY":105,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: D3{D3}","Enabled":false,"type":0,"refX":92,"refY":92,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: D4{D4}","Enabled":false,"type":0,"refX":108,"refY":92,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true}],"InternationalName":{"Jp":"エヌオー：メルトダウン（散開）"}}""",
    """~Lv2~{"Name":"Enuo: Meltdown (AoE)","ZoneLockH":[1362],"ElementsL":[{"Name":"(14749>50042)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50042],"onlyVisible":false,"Conditional":true},{"Name":"Circle: Self","type":1,"radius":5,"color":4281143986,"Filled":true,"fillIntensity":0.3,"thicc":3,"refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true},{"Name":"Circle: Others","type":1,"radius":5,"color":4281143986,"Filled":false,"fillIntensity":0,"thicc":3,"refActorPlaceholder":["<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"onlyVisible":true}],"InternationalName":{"Jp":"エヌオー：メルトダウン（AoE）"}}""",
    """~Lv2~{"Name":"Enuo: Airy Emptiness","ZoneLockH":[1362],"ElementsL":[{"Name":"(14749>50032)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50032],"onlyVisible":true,"Conditional":true,"refActorUseCastTime":true,"refActorCastTimeMin":0,"refActorCastTimeMax":5.4,"refActorUseOvercast":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3863911207,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"2-stack","refActorPlaceholder":["<t1>","<t2>","<h1>","<h2>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"ペア割り"}},{"Name":"Circle+Text: MT/D3{MT}","Enabled":false,"type":0,"refX":100,"refY":94,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/D3","color":4286593581,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4286593581,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: MT/D3{D3}","Enabled":false,"type":0,"refX":100,"refY":94,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/D3","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: MT/D3{!MT,D3}","type":0,"refX":100,"refY":94,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/D3","color":2575317549,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2575317549,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: ST/D4{ST}","Enabled":false,"type":0,"refX":100,"refY":106,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/D4","color":4286593581,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4286593581,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: ST/D4{D4}","Enabled":false,"type":0,"refX":100,"refY":106,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/D4","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: ST/D4{!ST,D4}","type":0,"refX":100,"refY":106,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/D4","color":2575317549,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2575317549,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: H1/D1{H1}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H1/D1","color":4280575540,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280575540,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: H1/D1{D1}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H1/D1","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: H1/D1{!H1,D1}","type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H1/D1","color":2569299508,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2569299508,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: H2/D2{H2}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H2/D2","color":4280575540,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280575540,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: H2/D2{D2}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H2/D2","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: H2/D2{!H2,D2}","type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"H2/D2","color":2569299508,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2569299508,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Tether: MT/D3{MT}","Enabled":false,"type":0,"refX":100,"refY":94,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: MT/D3{D3}","Enabled":false,"type":0,"refX":100,"refY":94,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: ST/D4{ST}","Enabled":false,"type":0,"refX":100,"refY":106,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: ST/D4{D4}","Enabled":false,"type":0,"refX":100,"refY":106,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: H1/D1{H1}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: H1/D1{D1}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: H2/D2{H2}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: H2/D2{D2}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Cone: t1","type":4,"radius":20,"coneAngleMin":-30,"coneAngleMax":30,"color":4283341607,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":642685735,"endFillColor":642685735,"castAnimation":3,"animationColor":2152635175,"thicc":3,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50032],"refActorUseCastTime":true,"refActorCastTimeMin":0,"refActorCastTimeMax":5.4,"refActorUseOvercast":true,"onlyVisible":true,"FaceMe":true,"faceplayer":"<t1>"},{"Name":"Cone: t2","type":4,"radius":20,"coneAngleMin":-30,"coneAngleMax":30,"color":4283341607,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":642685735,"endFillColor":642685735,"castAnimation":3,"animationColor":2152635175,"thicc":3,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50032],"refActorUseCastTime":true,"refActorCastTimeMin":0,"refActorCastTimeMax":5.4,"refActorUseOvercast":true,"onlyVisible":true,"FaceMe":true,"faceplayer":"<t2>"},{"Name":"Cone: h1","type":4,"radius":20,"coneAngleMin":-30,"coneAngleMax":30,"color":4283341607,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":642685735,"endFillColor":642685735,"castAnimation":3,"animationColor":2152635175,"thicc":3,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50032],"refActorUseCastTime":true,"refActorCastTimeMin":0,"refActorCastTimeMax":5.4,"refActorUseOvercast":true,"onlyVisible":true,"FaceMe":true,"faceplayer":"<h1>"},{"Name":"Cone: h2","type":4,"radius":20,"coneAngleMin":-30,"coneAngleMax":30,"color":4283341607,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":642685735,"endFillColor":642685735,"castAnimation":3,"animationColor":2152635175,"thicc":3,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50032],"refActorUseCastTime":true,"refActorCastTimeMin":0,"refActorCastTimeMax":5.4,"refActorUseOvercast":true,"onlyVisible":true,"FaceMe":true,"faceplayer":"<h2>"}],"InternationalName":{"Jp":"エヌオー：拡散波動"}}""",
    """~Lv2~{"Name":"Enuo: Dense Emptiness","ZoneLockH":[1362],"ElementsL":[{"Name":"(14749>50033)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50033],"onlyVisible":true,"Conditional":true,"refActorUseCastTime":true,"refActorCastTimeMin":0,"refActorCastTimeMax":4.7,"refActorUseOvercast":true},{"Name":"[4-stack target]","type":1,"radius":0,"Filled":false,"thicc":0,"IsCapturing":true,"refActorComparisonType":5,"refActorPlaceholder":["<h1>","<h2>"]},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3861145140,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"4-stack","overlayTextIntl":{"Jp":"4:4頭割り"},"refActorComparisonType":5,"refActorPlaceholder":["<h1>","<h2>"]},{"Name":"Circle+Text: MT/H1/D1/D3{MT}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/H1/D1/D3","color":4286593581,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4286593581,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: MT/H1/D1/D3{H1}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/H1/D1/D3","color":4280575540,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280575540,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: MT/H1/D1/D3{D1,D3}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/H1/D1/D3","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: MT/H1/D1/D3{!MT,H1,D1,D3}","type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/H1/D1/D3","color":2570269491,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2570269491,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: ST/H2/D2/D4{ST}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/H2/D2/D4","color":4286593581,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4286593581,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: ST/H2/D2/D4{H2}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/H2/D2/D4","color":4280575540,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280575540,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: ST/H2/D2/D4{D2,D4}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/H2/D2/D4","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: ST/H2/D2/D4{!ST,H2,D2,D4}","type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/H2/D2/D4","color":2570269491,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2570269491,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Tether: MT/H1/D1/D3{MT}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: MT/H1/D1/D3{H1}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: MT/H1/D1/D3{D1,D3}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: ST/H2/D2/D4{ST}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: ST/H2/D2/D4{H2}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: ST/H2/D2/D4{D2,D4}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Cone: 4-stack target","type":4,"radius":20,"coneAngleMin":-50,"coneAngleMax":50,"color":4283341607,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":642685735,"endFillColor":642685735,"castAnimation":3,"animationColor":2152635175,"thicc":3,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50033],"refActorUseCastTime":true,"refActorCastTimeMin":0,"refActorCastTimeMax":4.7,"refActorUseOvercast":true,"onlyVisible":true,"FaceMe":true,"faceplayer":"<element:[4-stack target]>"}],"InternationalName":{"Jp":"エヌオー：集束波動"}}""",
    """~Lv2~{"Name":"Enuo: Gaze of the Void","ZoneLockH":[1362],"ElementsL":[{"Name":"Cone 1","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0},{"Name":"Cone 2","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0},{"Name":"Cone 3","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0},{"Name":"Cone 4","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0},{"Name":"Cone 5","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0},{"Name":"Cone 6","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0},{"Name":"Cone 7","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0},{"Name":"Cone 8","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0},{"Name":"Cone 9","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0},{"Name":"Cone 10","type":4,"radius":20,"coneAngleMin":-23,"coneAngleMax":22,"AdditionalRotation":0.008726646259971648,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554,"thicc":3,"refActorComparisonType":2,"refActorRequireCast":true,"refActorCastId":[50005],"UseCastRotation":true,"refActorObjectID":0}],"InternationalName":{"Jp":"エヌオー：混沌の激流"}}""",
    """~Lv2~{"Name":"Enuo: Gaze of the Void (Orbs)","ZoneLockH":[1362],"ElementsL":[{"Name":"(19909)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":19909,"refActorComparisonType":3,"onlyVisible":true,"Conditional":true},{"Name":"(19910)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":19910,"refActorComparisonType":3,"onlyVisible":true,"Conditional":true},{"Name":"Text 5s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Debuff ends in 5s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[2941],"refActorUseBuffTime":true,"refActorBuffTimeMin":4,"refActorBuffTimeMax":5,"overlayTextIntl":{"En":"Debuff ends in 5s","Jp":"デバフ終了まで5秒"}},{"Name":"Text 4s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Debuff ends in 4s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[2941],"refActorUseBuffTime":true,"refActorBuffTimeMin":3,"refActorBuffTimeMax":4,"overlayTextIntl":{"En":"Debuff ends in 4s","Jp":"デバフ終了まで4秒"}},{"Name":"Text 3s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Debuff ends in 3s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[2941],"refActorUseBuffTime":true,"refActorBuffTimeMin":2,"refActorBuffTimeMax":3,"overlayTextIntl":{"En":"Debuff ends in 3s","Jp":"デバフ終了まで3秒"}},{"Name":"Text 2s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Debuff ends in 2s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[2941],"refActorUseBuffTime":true,"refActorBuffTimeMin":1,"refActorBuffTimeMax":2,"overlayTextIntl":{"En":"Debuff ends in 2s","Jp":"デバフ終了まで2秒"}},{"Name":"Text 1s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Debuff ends in 1s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[2941],"refActorUseBuffTime":true,"refActorBuffTimeMin":0,"refActorBuffTimeMax":1,"overlayTextIntl":{"En":"Debuff ends in 1s","Jp":"デバフ終了まで1秒"}},{"Name":"Text: MT/ST①{MT,ST}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"MT/ST①","overlayBGColor":4286593581,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":2.5,"Enabled":false,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: MT/ST①{!MT,ST}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"MT/ST①","overlayBGColor":2570269491,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":1.5,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: MT/ST②{MT,ST}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"MT/ST②","overlayBGColor":4286593581,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":2.5,"Enabled":false,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: MT/ST②{!MT,ST}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"MT/ST②","overlayBGColor":2570269491,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":1.5,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: H1/H2①{H1,H2}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"H1/H2①","overlayBGColor":4280575540,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":2.5,"Enabled":false,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: H1/H2①{!H1,H2}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"H1/H2①","overlayBGColor":2570269491,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":1.5,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: H1/H2②{H1,H2}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"H1/H2②","overlayBGColor":4280575540,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":2.5,"Enabled":false,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: H1/H2②{!H1,H2}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"H1/H2②","overlayBGColor":2570269491,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":1.5,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: D1/D2①{D1,D2}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"D1/D2①","overlayBGColor":4280821875,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":2.5,"Enabled":false,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: D1/D2①{!D1,D2}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"D1/D2①","overlayBGColor":2570269491,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":1.5,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: D1/D2②{D1,D2}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"D1/D2②","overlayBGColor":4280821875,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":2.5,"Enabled":false,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: D1/D2②{!D1,D2}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"D1/D2②","overlayBGColor":2570269491,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":1.5,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: D3/D4①{D3,D4}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"D3/D4①","overlayBGColor":4280821875,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":2.5,"Enabled":false,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: D3/D4①{!D3,D4}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"D3/D4①","overlayBGColor":2570269491,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":1.5,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: D3/D4②{D3,D4}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"D3/D4②","overlayBGColor":4280821875,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":2.5,"Enabled":false,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Text: D3/D4②{!D3,D4}","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"D3/D4②","overlayBGColor":2570269491,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":1.5,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Circle (filled): ②","type":1,"radius":0,"color":4293942364,"Filled":true,"fillIntensity":0.3,"thicc":3,"overlayBGColor":3874511964,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"refActorDataID":19909,"refActorComparisonType":3,"onlyVisible":true,"includeHitbox":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":406},{"Name":"Circle (filled): ①","type":1,"radius":0,"color":4282163445,"Filled":true,"fillIntensity":0.3,"thicc":3,"overlayBGColor":3862733045,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"refActorDataID":19909,"refActorComparisonType":3,"onlyVisible":true,"includeHitbox":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":407},{"Name":"Circle (filled): Tank ②","type":1,"radius":0,"color":4293942364,"Filled":true,"fillIntensity":0.3,"thicc":3,"refActorDataID":19910,"refActorComparisonType":3,"onlyVisible":true,"includeHitbox":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":406},{"Name":"Circle (filled): Tank ①","type":1,"radius":0,"color":4282163445,"Filled":true,"fillIntensity":0.3,"thicc":3,"refActorDataID":19910,"refActorComparisonType":3,"onlyVisible":true,"includeHitbox":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":407},{"Name":"Circle (outline): ②","type":1,"radius":3,"color":4293942364,"Filled":false,"fillIntensity":0,"thicc":3,"refActorDataID":19909,"refActorComparisonType":3,"onlyVisible":true,"includeHitbox":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":406},{"Name":"Circle (outline): ①","type":1,"radius":3,"color":4282163445,"Filled":false,"fillIntensity":0,"thicc":3,"refActorDataID":19909,"refActorComparisonType":3,"onlyVisible":true,"includeHitbox":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":407},{"Name":"Circle (outline): Tank ②","type":1,"radius":4,"color":4293942364,"Filled":false,"fillIntensity":0,"thicc":3,"refActorDataID":19910,"refActorComparisonType":3,"onlyVisible":true,"includeHitbox":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":406},{"Name":"Circle (outline): Tank ①","type":1,"radius":4,"color":4282163445,"Filled":false,"fillIntensity":0,"thicc":3,"refActorDataID":19910,"refActorComparisonType":3,"onlyVisible":true,"includeHitbox":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherParam2":407},{"Name":"Tether: MT/ST①{MT,ST}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Tether: MT/ST②{MT,ST}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Tether: H1/H2①{H1,H2}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Tether: H1/H2②{H1,H2}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Tether: D1/D2①{D1,D2}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Tether: D1/D2②{D1,D2}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Tether: D3/D4①{D3,D4}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorComparisonType":2,"refActorObjectID":0},{"Name":"Tether: D3/D4②{D3,D4}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorComparisonType":2,"refActorObjectID":0}],"InternationalName":{"Jp":"エヌオー：混沌の激流（玉）"}}""",
    """~Lv2~{"Name":"Enuo: Deep Freeze","ZoneLockH":[1362],"ElementsL":[{"Name":"(50044)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50044],"Conditional":true},{"Name":"Circle: Target 1","type":1,"radius":10,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true},{"Name":"Circle: Target 2","type":1,"radius":10,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true},{"Name":"Circle: Target 3","type":1,"radius":10,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true},{"Name":"Circle: Target 4","type":1,"radius":10,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true},{"Name":"(50044 5s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50044],"refActorUseCastTime":true,"refActorCastTimeMin":1.0,"refActorCastTimeMax":2.0,"Conditional":true,"ConditionalReset":true},{"Name":"Text 5s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze in 5s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"氷結開始まで5秒"}},{"Name":"(50044 4s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50044],"refActorUseCastTime":true,"refActorCastTimeMin":2.0,"refActorCastTimeMax":3.0,"Conditional":true,"ConditionalReset":true},{"Name":"Text 4s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze in 4s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"氷結開始まで4秒"}},{"Name":"(50044 3s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50044],"refActorUseCastTime":true,"refActorCastTimeMin":3.0,"refActorCastTimeMax":4.0,"Conditional":true,"ConditionalReset":true},{"Name":"Text 3s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze in 3s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"氷結開始まで3秒"}},{"Name":"(50044 2s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50044],"refActorUseCastTime":true,"refActorCastTimeMin":4.0,"refActorCastTimeMax":5.0,"Conditional":true,"ConditionalReset":true},{"Name":"Text 2s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze in 2s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"氷結開始まで2秒"}},{"Name":"(50044 1s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50044],"refActorUseCastTime":true,"refActorCastTimeMin":5.0,"refActorCastTimeMax":6.0,"Conditional":true,"ConditionalReset":true},{"Name":"Text 1s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze in 1s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"氷結開始まで1秒"}}],"InternationalName":{"Jp":"エヌオー：ディープフリーズ"}}""",
    """~Lv2~{"Name":"Enuo: Deep Freeze (Debuff)","ZoneLockH":[1362],"ElementsL":[{"Name":"Text 5s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze ends in 5s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[3523],"refActorUseBuffTime":true,"refActorBuffTimeMin":4,"refActorBuffTimeMax":5,"overlayTextIntl":{"Jp":"氷結終了まで5秒"}},{"Name":"Text 4s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze ends in 4s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[3523],"refActorUseBuffTime":true,"refActorBuffTimeMin":3,"refActorBuffTimeMax":4,"overlayTextIntl":{"Jp":"氷結終了まで4秒"}},{"Name":"Text 3s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze ends in 3s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[3523],"refActorUseBuffTime":true,"refActorBuffTimeMin":2,"refActorBuffTimeMax":3,"overlayTextIntl":{"Jp":"氷結終了まで3秒"}},{"Name":"Text 2s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze ends in 2s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[3523],"refActorUseBuffTime":true,"refActorBuffTimeMin":1,"refActorBuffTimeMax":2,"overlayTextIntl":{"Jp":"氷結終了まで2秒"}},{"Name":"Text 1s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Freeze ends in 1s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"refActorRequireBuff":true,"refActorBuffId":[3523],"refActorUseBuffTime":true,"refActorBuffTimeMin":0,"refActorBuffTimeMax":1,"overlayTextIntl":{"Jp":"氷結終了まで1秒"}}],"InternationalName":{"Jp":"エヌオー：ディープフリーズ（デバフ）"}}""",
    """~Lv2~{"Name":"Looming Shadow: Voidal Turbulence (Cones)","ZoneLockH":[1362],"ElementsL":[{"Name":"(50013)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50013],"Conditional":true},{"Name":"[Fan target]","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"IsCapturing":true,"Nodraw":true,"refActorObjectID":0},{"Name":"[Fan target]","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"IsCapturing":true,"Nodraw":true,"refActorObjectID":0},{"Name":"[Fan target]","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"IsCapturing":true,"Nodraw":true,"refActorObjectID":0},{"Name":"[Fan target]","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"IsCapturing":true,"Nodraw":true,"refActorObjectID":0},{"Name":"[Fan target]","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"IsCapturing":true,"Nodraw":true,"refActorObjectID":0},{"Name":"[Fan target]","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"IsCapturing":true,"Nodraw":true,"refActorObjectID":0},{"Name":"[Fan target]","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"IsCapturing":true,"Nodraw":true,"refActorObjectID":0},{"Name":"[Fan target]","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"IsCapturing":true,"Nodraw":true,"refActorObjectID":0},{"Name":"Cone","type":4,"radius":60,"coneAngleMin":-30,"coneAngleMax":30,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorComparisonType":6,"FaceMe":true,"refActorNPCNameID":14752,"onlyTargetable":true,"faceplayer":"<element:[Fan target]>"},{"Name":"Text: Fan","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"Fan","overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"overlayTextIntl":{"Jp":"扇範囲"},"refActorComparisonType":2,"onlyVisible":true,"refActorObjectID":0},{"Name":"(Fan marker on me)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"Conditional":true,"ConditionalReset":true,"refActorObjectID":0},{"Name":"[Drop spot]","Enabled":false,"type":0,"refX":0,"refY":0,"radius":0,"Filled":false,"thicc":0,"Nodraw":true,"IsCapturing":true},{"Name":"Circle: Safe spot","Enabled":false,"type":0,"refX":0,"refY":0,"radius":1,"color":4284543088,"Filled":false,"thicc":5},{"Name":"Tether: Safe spot","Enabled":false,"type":0,"refX":0,"refY":0,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true}],"InternationalName":{"Jp":"虚ろなる巨影：無の渦流（扇範囲）"}}""",
    """~Lv2~{"Name":"Looming Shadow: Voidal Turbulence (Towers)","ZoneLockH":[1362],"ElementsL":[{"Name":"(Fan marker on someone)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"Conditional":true,"refActorObjectID":0},{"Name":"(No fan marker on me)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"Conditional":true,"ConditionalInvert":true,"refActorObjectID":0},{"Name":"(50013)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50013],"Conditional":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"thicc":0,"overlayText":"Soak tower","overlayBGColor":3862115123,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"overlayTextIntl":{"Jp":"塔踏み"},"refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true},{"Name":"Tether: MT/D1{MT,D1}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50013],"Enumeration":1,"EnumerationOrder":[1],"EnumerationCenter":{"X":100.0,"Y":100.0},"EnumerationStart":{"X":100.0,"Y":80.0}},{"Name":"Tether: ST/D2{ST,D2}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50013],"Enumeration":1,"EnumerationOrder":[2],"EnumerationCenter":{"X":100.0,"Y":100.0},"EnumerationStart":{"X":100.0,"Y":80.0}},{"Name":"Tether: H1/D3{H1,D3}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50013],"Enumeration":1,"EnumerationOrder":[-2],"EnumerationCenter":{"X":100.0,"Y":100.0},"EnumerationStart":{"X":100.0,"Y":80.0}},{"Name":"Tether: H2/D4{H2,D4}","Enabled":false,"type":1,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50013],"Enumeration":1,"EnumerationOrder":[-1],"EnumerationCenter":{"X":100.0,"Y":100.0},"EnumerationStart":{"X":100.0,"Y":80.0}}],"InternationalName":{"Jp":"虚ろなる巨影：無の渦流（塔踏み）"},"ConditionalAnd":true}""",
    """~Lv2~{"Name":"Looming Shadow: Voidal Turbulence (Towers, fan target)","ZoneLockH":[1362],"InternationalName":{"Jp":"虚ろなる巨影：無の渦流（塔踏み・扇の対象）"},"ElementsL":[{"Name":"(Fan marker on me)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorComparisonType":2,"Conditional":true,"ConditionalInvert":false,"refActorObjectID":0},{"Name":"Circle","type":1,"radius":6,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50013]}]}""",
    """~Lv2~{"Name":"Protective Shadow: Drain Touch","ZoneLockH":[1362],"ElementsL":[{"Name":"(14755>50018)","type":1,"radius":0.0,"Filled":false,"thicc":0.0,"refActorNPCNameID":14755,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50018],"onlyVisible":true,"Conditional":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"]},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3862115123,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Interject","refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"インタージェクト"},"refActorPlaceholder":["<me>"]}],"InternationalName":{"Jp":"虚ろなる影の護り手：ドレインタッチ"}}""",
    """~Lv2~{"Name":"Protective Shadow: Weight of Nothing","ZoneLockH":[1362],"ElementsL":[{"Name":"Line 1","type":2,"radius":4,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"Enabled":false},{"Name":"Line 2","type":2,"radius":4,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"Enabled":false},{"Name":"Line 3","type":2,"radius":4,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"Enabled":false},{"Name":"Line 4","type":2,"radius":4,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"Enabled":false},{"Name":"(14755 tethered to me)","type":1,"radius":0.0,"Filled":false,"thicc":0.0,"refActorNPCNameID":14755,"refActorComparisonType":6,"Conditional":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"]},{"Name":"(50021)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50021],"Conditional":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Invuln","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"無敵受け"}}],"InternationalName":{"Jp":"虚ろなる影の護り手：高圧波動"},"ConditionalAnd":true}""",
    """~Lv2~{"Name":"Aggressive Shadow: Demon Eye","ZoneLockH":[1362],"ElementsL":[{"Name":"(14756 not tethered to me)","type":1,"radius":0.0,"Filled":false,"thicc":0.0,"refActorNPCNameID":14756,"refActorComparisonType":6,"Conditional":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"ConditionalInvert":true},{"Name":"Circle","type":1,"radius":20,"color":4281143986,"thicc":3,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50023],"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554},{"Name":"(14756 tethered to me)","type":1,"radius":0.0,"Filled":false,"thicc":0.0,"refActorNPCNameID":14756,"refActorComparisonType":6,"Conditional":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"ConditionalReset":true},{"Name":"(50023)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50023],"Conditional":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Look away","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"視線切り"}}],"InternationalName":{"Jp":"虚ろなる影の攻め手：悪魔の瞳"},"ConditionalAnd":true}""",
    """~Lv2~{"Name":"Soothing Shadow: Curse of the Flesh","ZoneLockH":[1362],"ElementsL":[{"Name":"(14757 tethered to me)","type":1,"radius":0.0,"Filled":false,"thicc":0.0,"refActorNPCNameID":14757,"refActorComparisonType":6,"Conditional":true,"refActorTether":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"]},{"Name":"(50025)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50025],"Conditional":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Esuna","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"エスナ"}}],"InternationalName":{"Jp":"虚ろなる影の癒し手：病の呪詛"},"ConditionalAnd":true}""",
    """~Lv2~{"Name":"Shadow: Nothingness","ZoneLockH":[1362],"ElementsL":[{"Name":"Line","type":3,"offY":100,"radius":2,"color":4281143986,"Filled":true,"fillIntensity":0.3,"thicc":3,"includeRotation":true,"UseCastRotation":true,"onlyVisible":true,"refActorNPCNameID":14755,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50017],"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554},{"Name":"Line","type":3,"offY":100,"radius":2,"color":4281143986,"Filled":true,"fillIntensity":0.3,"thicc":3,"includeRotation":true,"UseCastRotation":true,"onlyVisible":true,"refActorNPCNameID":14756,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50017],"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554},{"Name":"Line","type":3,"offY":100,"radius":2,"color":4281143986,"Filled":true,"fillIntensity":0.3,"thicc":3,"includeRotation":true,"UseCastRotation":true,"onlyVisible":true,"refActorNPCNameID":14757,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50017],"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"castAnimation":3,"animationColor":2150437554}],"InternationalName":{"Jp":"虚ろなる影：無の波動"}}""",
    """~Lv2~{"Name":"Enuo: Lightless World","ZoneLockH":[1362],"ElementsL":[{"Name":"(14749>50029)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50029],"onlyVisible":true,"Conditional":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3862115123,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Raidwide","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"全体攻撃"}}],"InternationalName":{"Jp":"エヌオー：ライトレス・ワールド"}}""",
    """~Lv2~{"Name":"Enuo: Armageddon","ZoneLockH":[1362],"ElementsL":[{"Name":"(14749>49972)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[49972],"onlyVisible":true,"Conditional":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3862115123,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Raidwide","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"全体攻撃"}}],"InternationalName":{"Jp":"エヌオー：アルマゲスト"}}""",
    """~Lv2~{"Name":"Enuo: Shrouded Holy","ZoneLockH":[1362],"ElementsL":[{"Name":"(50046)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":9020,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[50046],"Conditional":true},{"Name":"Text: 4-stack 1","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3861145140,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"4-stack","refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true,"overlayTextIntl":{"Jp":"4:4頭割り"}},{"Name":"Text: 4-stack 2","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3861145140,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"4-stack","refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true,"overlayTextIntl":{"Jp":"4:4頭割り"}},{"Name":"Circle+Text: MT/H1/D1/D3{MT}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/H1/D1/D3","color":4286593581,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4286593581,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: MT/H1/D1/D3{H1}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/H1/D1/D3","color":4280575540,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280575540,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: MT/H1/D1/D3{D1,D3}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/H1/D1/D3","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: MT/H1/D1/D3{!MT,H1,D1,D3}","type":0,"refX":94,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"MT/H1/D1/D3","color":2570269491,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2570269491,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Circle+Text: ST/H2/D2/D4{ST}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/H2/D2/D4","color":4286593581,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4286593581,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: ST/H2/D2/D4{H2}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/H2/D2/D4","color":4280575540,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280575540,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: ST/H2/D2/D4{D2,D4}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/H2/D2/D4","color":4280821875,"fillIntensity":0.3,"thicc":5,"overlayBGColor":4280821875,"overlayVOffset":1,"overlayFScale":2.5},{"Name":"Circle+Text: ST/H2/D2/D4{!ST,H2,D2,D4}","type":0,"refX":106,"refY":100,"radius":1,"Filled":true,"overlayTextColor":4294967295,"overlayText":"ST/H2/D2/D4","color":2570269491,"fillIntensity":0.3,"thicc":3,"overlayBGColor":2570269491,"overlayVOffset":0.5,"overlayFScale":1.5},{"Name":"Tether: MT/H1/D1/D3{MT}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: MT/H1/D1/D3{H1}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: MT/H1/D1/D3{D1,D3}","Enabled":false,"type":0,"refX":94,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: ST/H2/D2/D4{ST}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: ST/H2/D2/D4{H2}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Tether: ST/H2/D2/D4{D2,D4}","Enabled":false,"type":0,"refX":106,"refY":100,"radius":0,"color":4284543088,"Filled":false,"thicc":5,"tether":true},{"Name":"Circle: Target 1","type":1,"radius":6,"color":4283341607,"Filled":true,"fillIntensity":0.3,"thicc":3,"refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true},{"Name":"Circle: Target 2","type":1,"radius":6,"color":4283341607,"Filled":true,"fillIntensity":0.3,"thicc":3,"refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true}],"InternationalName":{"Jp":"エヌオー：シャドウホーリー"}}""",
    """~Lv2~{"Name":"Enuo: Dimension Zero","ZoneLockH":[1362],"ElementsL":[{"Name":"(14749>50047)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50047],"onlyVisible":true,"Conditional":true},{"Name":"[Stack target]","type":1,"radius":0,"Filled":false,"thicc":0,"Nodraw":true,"IsCapturing":true,"refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true},{"Name":"Text: Stack","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3863911207,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Stack","refActorComparisonType":2,"refActorObjectID":0,"onlyVisible":true,"overlayTextIntl":{"Jp":"頭割り"}},{"Name":"Line","type":3,"offY":20,"radius":4,"color":4283341607,"Filled":true,"fillIntensity":0.3,"thicc":3,"includeRotation":true,"FaceMe":true,"faceplayer":"<element:[Stack target]>","onlyVisible":true,"refActorNPCNameID":14749,"refActorComparisonType":6}],"InternationalName":{"Jp":"エヌオー：ディメンションゼロ"}}""",
    """~Lv2~{"Name":"Enuo: Naught Hunts","ZoneLockH":[1362],"ElementsL":[{"Name":"Circle","type":1,"radius":6,"color":4281143986,"Filled":true,"fillIntensity":0.3,"overrideFillColor":true,"originFillColor":640488114,"endFillColor":640488114,"thicc":3,"refActorDataID":20149,"refActorComparisonType":3,"onlyVisible":true},{"Name":"(48475 5s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":1.0,"refActorCastTimeMax":2.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true},{"Name":"Text 5s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 5s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで5秒"}},{"Name":"(48475 4s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":2.0,"refActorCastTimeMax":3.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true},{"Name":"Text 4s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 4s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで4秒"}},{"Name":"(48475 3s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":3.0,"refActorCastTimeMax":4.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true},{"Name":"Text 3s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 3s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで3秒"}},{"Name":"(48475 2s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":4.0,"refActorCastTimeMax":5.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true},{"Name":"Text 2s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 2s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで2秒"}},{"Name":"(48475 1s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":5.0,"refActorCastTimeMax":6.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true},{"Name":"Text 1s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 1s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで1秒"}},{"Name":"(48475 next 5s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":10.0,"refActorCastTimeMax":11.0,"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"(405 to me 5s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"refActorTether":true,"refActorTetherParam2":405,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true},{"Name":"Next 5s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 5s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで5秒"}},{"Name":"(48475 next 4s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":11.0,"refActorCastTimeMax":12.0,"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"(405 to me 4s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"refActorTether":true,"refActorTetherParam2":405,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true},{"Name":"Next 4s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 4s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで4秒"}},{"Name":"(48475 next 3s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":12.0,"refActorCastTimeMax":13.0,"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"(405 to me 3s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"refActorTether":true,"refActorTetherParam2":405,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true},{"Name":"Next 3s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 3s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで3秒"}},{"Name":"(48475 next 2s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":13.0,"refActorCastTimeMax":14.0,"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"(405 to me 2s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"refActorTether":true,"refActorTetherParam2":405,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true},{"Name":"Next 2s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 2s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで2秒"}},{"Name":"(48475 next 1s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":14.0,"refActorCastTimeMax":15.0,"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"(405 to me 1s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorPlaceholder":["<1>","<2>","<3>","<4>","<5>","<6>","<7>","<8>"],"refActorComparisonType":5,"refActorTether":true,"refActorTetherParam2":405,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true},{"Name":"Next 1s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt starts in 1s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡開始まで1秒"}},{"Name":"(48475 1st end 5s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":10.0,"refActorCastTimeMax":11.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End1 5s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 5s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで5秒"}},{"Name":"(48475 1st end 4s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":11.0,"refActorCastTimeMax":12.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End1 4s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 4s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで4秒"}},{"Name":"(48475 1st end 3s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":12.0,"refActorCastTimeMax":13.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End1 3s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 3s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで3秒"}},{"Name":"(48475 1st end 2s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":13.0,"refActorCastTimeMax":14.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End1 2s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 2s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで2秒"}},{"Name":"(48475 1st end 1s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":14.0,"refActorCastTimeMax":15.0,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End1 1s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 1s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで1秒"}},{"Name":"(48475 2nd end 5s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":17.5,"refActorCastTimeMax":18.5,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End2 5s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 5s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで5秒"}},{"Name":"(48475 2nd end 4s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":18.5,"refActorCastTimeMax":19.5,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End2 4s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 4s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで4秒"}},{"Name":"(48475 2nd end 3s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":19.5,"refActorCastTimeMax":20.5,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End2 3s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 3s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで3秒"}},{"Name":"(48475 2nd end 2s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":20.5,"refActorCastTimeMax":21.5,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End2 2s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 2s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで2秒"}},{"Name":"(48475 2nd end 1s)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorDataID":20149,"refActorComparisonType":3,"refActorRequireCast":true,"refActorCastId":[48475],"refActorUseCastTime":true,"refActorCastTimeMin":21.5,"refActorCastTimeMax":22.5,"refActorTether":true,"refActorTetherParam2":404,"refActorIsTetherSource":true,"refActorIsTetherLive":true,"refActorTetherConnectedWithPlayer":["<me>"],"Conditional":true,"ConditionalReset":true,"refActorUseOvercast":true},{"Name":"End2 1s","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Hunt ends in 1s","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"追跡終了まで1秒"}}],"InternationalName":{"Jp":"エヌオー：無の追跡"},"ConditionalAnd":true}""",
    """~Lv2~{"Name":"Enuo: Armageddon (Enrage)","ZoneLockH":[1362],"ElementsL":[{"Name":"(14749>50050)","type":1,"radius":0,"Filled":false,"thicc":0,"refActorNPCNameID":14749,"refActorComparisonType":6,"refActorRequireCast":true,"refActorCastId":[50050],"onlyVisible":true,"Conditional":true},{"Name":"Text","type":1,"radius":0,"Filled":false,"fillIntensity":0.3,"overlayBGColor":3858759808,"overlayTextColor":4294967295,"overlayVOffset":2.5,"overlayFScale":3,"thicc":0,"overlayText":"Enrage","refActorPlaceholder":["<me>"],"refActorComparisonType":5,"onlyVisible":true,"overlayTextIntl":{"Jp":"時間切れ"}}],"InternationalName":{"Jp":"エヌオー：アルマゲスト（時間切れ）"}}""",
  ];
}
