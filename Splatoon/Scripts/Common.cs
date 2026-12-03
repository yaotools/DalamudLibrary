using Dalamud.Game;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using ECommons.Configuration;
using ECommons.GameHelpers;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using Splatoon.SplatoonScripting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace YaoTools;

public class Common : SplatoonScript
{
  public override HashSet<uint>? ValidTerritories => null;
  public override Metadata Metadata => new(1, "YAO");

  private const long HideBmrHoldMs = 2000;
  private static readonly List<string> HideSetting = ["BossModuleConfig", "ProjectRadarInto3DWorld", "false"];
  private static readonly string[] Positions = ["MT", "ST", "H1", "H2", "D1", "D2", "D3", "D4"];

  private static readonly (Job Job, string En, string Ja)[] JobList =
  [
    (Job.PLD, "Paladin", "ナイト"), (Job.WAR, "Warrior", "戦士"), (Job.DRK, "Dark Knight", "暗黒騎士"), (Job.GNB, "Gunbreaker", "ガンブレイカー"),
    (Job.WHM, "White Mage", "白魔道士"), (Job.SCH, "Scholar", "学者"), (Job.AST, "Astrologian", "占星術師"), (Job.SGE, "Sage", "賢者"),
    (Job.MNK, "Monk", "モンク"), (Job.DRG, "Dragoon", "竜騎士"), (Job.NIN, "Ninja", "忍者"), (Job.SAM, "Samurai", "侍"), (Job.RPR, "Reaper", "リーパー"), (Job.VPR, "Viper", "ヴァイパー"),
    (Job.BRD, "Bard", "吟遊詩人"), (Job.MCH, "Machinist", "機工士"), (Job.DNC, "Dancer", "踊り子"),
    (Job.BLM, "Black Mage", "黒魔道士"), (Job.SMN, "Summoner", "召喚士"), (Job.RDM, "Red Mage", "赤魔道士"), (Job.PCT, "Pictomancer", "ピクトマンサー"),
  ];

  private static bool IsJapanese => Svc.Data.Language == ClientLanguage.Japanese;
  private static string T(string en, string ja) => IsJapanese ? ja : en;

  public class JobPosition
  {
    public Job Job = Job.PLD;
    public string Position = "MT";
  }

  public class Config : IEzConfig
  {
    public List<JobPosition> JobPositionList = [];
    public Dictionary<string, uint> Colors = [];
    public float MarkerThickness = DefaultThickness;
    public float TetherThickness = DefaultTetherThickness;
    public float SpreadThickness = DefaultSpreadThickness;
    public float TextScale = DefaultTextScale;
    public float TextHeight = DefaultTextHeight;
    public float SpreadTextScale = DefaultSpreadTextScale;
    public float SpreadTextHeight = DefaultSpreadTextHeight;
    public bool HideBmrRadar = true;
  }
  private Config C => Controller.GetConfig<Config>();

  private const float DefaultThickness = 3f;
  private const float DefaultTetherThickness = 5f;
  private const float DefaultTextScale = 3f;
  private const float DefaultTextHeight = 2.5f;
  private const float DefaultSpreadThickness = 5f;
  private const float DefaultSpreadTextScale = 2.5f;
  private const float DefaultSpreadTextHeight = 1f;
  private const float OtherSpreadSizeRate = 0.6f;
  private const float OtherSpreadHeightRate = 0.5f;

  private static readonly Dictionary<string, uint> DefaultColors = new()
  {
    ["Danger"] = 0x4d2d12b2,
    ["Bait"] = 0x4de040b0,
    ["Stack"] = 0x4d4e9b27,
    ["Tether"] = 0xff60f070,
    ["TextBasicBg"] = 0xe6333333,
    ["TextBasicFg"] = 0xffffffff,
    ["TextWarnBg"] = 0xe6000080,
    ["TextWarnFg"] = 0xffffffff,
    ["TextStackBg"] = 0xe6246634,
    ["TextStackFg"] = 0xffffffff,
    ["TankBg"] = 0xff803a2d,
    ["TankFg"] = 0xffffffff,
    ["HealerBg"] = 0xff246634,
    ["HealerFg"] = 0xffffffff,
    ["DpsBg"] = 0xff282873,
    ["DpsFg"] = 0xffffffff,
  };

  private static readonly (string Key, string En, string Ja) TetherName = ("Tether", "Safe spot / Spread", "安置・散開");
  private static readonly (string Key, string En, string Ja)[] Markers = [("Danger", "Danger zone", "危険範囲"), ("Bait", "Bait AoE", "誘導範囲"), ("Stack", "Stack", "頭割り")];
  private static readonly (string Key, string En, string Ja)[] Texts = [("TextBasic", "Basic", "基本"), ("TextWarn", "Warning", "警告"), ("TextStack", "Stack", "頭割り")];
  private static readonly (string Key, string En, string Ja)[] Roles = [("Tank", "Tank", "タンク"), ("Healer", "Healer", "ヒーラー"), ("Dps", "DPS", "DPS")];

  private const string PositionIpcName = "YaoTools.Position";
  private const string ColorIpcName = "YaoTools.Color";
  private const string NumberIpcName = "YaoTools.Number";
  private bool hidden = false;
  private const string HideBmrIpcName = "YaoTools.HideBmr";
  private long hideRequestedAt = long.MinValue / 2;

  public override void OnUpdate()
  {
    var on = C.HideBmrRadar && Environment.TickCount64 - hideRequestedAt < HideBmrHoldMs;
    if (on && !hidden) Hide();
    else if (!on && hidden) Restore();
  }

  private void RequestHideBmr() => hideRequestedAt = Environment.TickCount64;

  public override void OnEnable()
  {
    try
    {
      Svc.PluginInterface.GetIpcProvider<string>(PositionIpcName).RegisterFunc(CurrentPosition);
      Svc.PluginInterface.GetIpcProvider<string, uint>(ColorIpcName).RegisterFunc(ColorOf);
      Svc.PluginInterface.GetIpcProvider<string, float>(NumberIpcName).RegisterFunc(NumberOf);
      Svc.PluginInterface.GetIpcProvider<object>(HideBmrIpcName).RegisterAction(RequestHideBmr);
    }
    catch (Exception e)
    {
      ECommons.Logging.PluginLog.Error($"[YaoTools.Common] {e.Message}");
    }
  }

  public override void OnDisable()
  {
    if (hidden) Restore();
    try
    {
      Svc.PluginInterface.GetIpcProvider<string>(PositionIpcName).UnregisterFunc();
      Svc.PluginInterface.GetIpcProvider<string, uint>(ColorIpcName).UnregisterFunc();
      Svc.PluginInterface.GetIpcProvider<string, float>(NumberIpcName).UnregisterFunc();
      Svc.PluginInterface.GetIpcProvider<object>(HideBmrIpcName).UnregisterAction();
    }
    catch (Exception e)
    {
      ECommons.Logging.PluginLog.Error($"[YaoTools.Common] {e.Message}");
    }
  }

  private string CurrentPosition()
  {
    var player = BasePlayer;
    if (player == null) return "";
    var job = player.Job;
    return C.JobPositionList.FirstOrDefault(x => x.Job == job)?.Position ?? "";
  }

  private uint ColorOf(string key)
  {
    if (C.Colors.TryGetValue(key, out var color)) return color;
    return DefaultColors.GetValueOrDefault(key);
  }

  private float NumberOf(string key) => key switch
  {
    "MarkerThickness" => C.MarkerThickness,
    "TetherThickness" => C.TetherThickness,
    "TextScale" => C.TextScale,
    "TextHeight" => C.TextHeight,
    "SpreadThickness" => C.SpreadThickness,
    "SpreadTextScale" => C.SpreadTextScale,
    "SpreadTextHeight" => C.SpreadTextHeight,
    "OtherSpreadThickness" => C.SpreadThickness * OtherSpreadSizeRate,
    "OtherSpreadTextScale" => C.SpreadTextScale * OtherSpreadSizeRate,
    "OtherSpreadTextHeight" => C.SpreadTextHeight * OtherSpreadHeightRate,
    _ => 0f,
  };

  private void Hide()
  {
    hidden = true;
    try
    {
      Svc.PluginInterface.GetIpcSubscriber<List<string>, List<string>>("BossMod.Configuration.SetTransient").InvokeFunc(HideSetting);
    }
    catch (Exception e)
    {
      ECommons.Logging.PluginLog.Error($"[YaoTools.Common] {e.Message}");
    }
  }

  private void Restore()
  {
    hidden = false;
    try
    {
      Svc.PluginInterface.GetIpcSubscriber<int>("BossMod.Configuration.ClearTransient").InvokeFunc();
    }
    catch (Exception e)
    {
      ECommons.Logging.PluginLog.Error($"[YaoTools.Common] {e.Message}");
    }
  }

  public override void OnSettingsDraw()
  {
    ImGuiEx.Text(T("■ Job positions", "■ ジョブごとのポジション"));
    for (var i = 0; i < C.JobPositionList.Count; i++)
    {
      var entry = C.JobPositionList[i];
      ImGui.PushID(i);
      ImGui.SetNextItemWidth(160f);
      if (ImGui.BeginCombo("##job", JobName(entry.Job), ImGuiComboFlags.HeightLarge))
      {
        foreach (var (job, en, ja) in JobList)
        {
          if (ImGui.Selectable(T(en, ja), entry.Job == job))
          {
            entry.Job = job;
          }
        }
        ImGui.EndCombo();
      }
      ImGui.SameLine();
      ImGui.SetNextItemWidth(80f);
      if (ImGui.BeginCombo("##pos", entry.Position))
      {
        foreach (var pos in Positions)
        {
          if (ImGui.Selectable(pos, entry.Position == pos))
          {
            entry.Position = pos;
          }
        }
        ImGui.EndCombo();
      }
      ImGui.SameLine();
      if (ImGuiEx.IconButton(FontAwesomeIcon.Trash))
      {
        C.JobPositionList.RemoveAt(i);
        ImGui.PopID();
        break;
      }
      ImGui.PopID();
    }
    if (ImGuiEx.IconButton(FontAwesomeIcon.Plus))
    {
      C.JobPositionList.Add(new());
    }
    ImGui.Separator();
    DrawLayoutSettings();
  }

  private void DrawLayoutSettings()
  {
    ImGuiEx.Text(T("■ Display", "■ 表示設定"));
    ImGuiEx.Text(T("Markers", "マーカー"));
    ImGui.Indent();
    foreach (var (key, en, ja) in Markers)
    {
      DrawSingleColor(key, T(en, ja), T("Fill color", "塗りの色"));
    }
    DrawSlider(T("Line thickness", "線の太さ"), "marker", ref C.MarkerThickness, 1f, 10f);
    ImGui.Unindent();
    ImGuiEx.Text(T("Tethers", "テザー"));
    ImGui.Indent();
    DrawSingleColor(TetherName.Key, T(TetherName.En, TetherName.Ja), T("Line color", "線の色"));
    DrawSlider(T("Line thickness", "線の太さ"), "tether", ref C.TetherThickness, 1f, 10f);
    ImGui.Unindent();
    ImGuiEx.Text(T("Text", "テキスト"));
    ImGui.Indent();
    foreach (var (key, en, ja) in Texts)
    {
      DrawBackgroundAndText(key, T(en, ja));
    }
    DrawSlider(T("Text size", "文字の大きさ"), "text", ref C.TextScale, 1f, 6f);
    DrawSlider(T("Text height", "表示する高さ"), "text", ref C.TextHeight, 0f, 6f);
    ImGui.Unindent();
    ImGuiEx.Text(T("Spread diagram", "散開図"));
    ImGui.Indent();
    foreach (var (key, en, ja) in Roles)
    {
      DrawBackgroundAndText(key, T(en, ja));
    }
    DrawSlider(T("Line thickness", "線の太さ"), "spread", ref C.SpreadThickness, 1f, 10f);
    DrawSlider(T("Text size", "文字の大きさ"), "spread", ref C.SpreadTextScale, 1f, 6f);
    DrawSlider(T("Text height", "表示する高さ"), "spread", ref C.SpreadTextHeight, 0f, 6f);
    ImGui.Unindent();
    ImGui.Checkbox(T("Hide the BossModReborn radar when it overlaps with markers", "マーカーと重複する場合はBossModRebornのレーダーを非表示にする"), ref C.HideBmrRadar);
    ImGui.BeginDisabled(IsDefaultDisplay);
    if (ImGui.Button(T("Reset to default", "初期値に戻す")))
    {
      C.Colors.Clear();
      C.MarkerThickness = DefaultThickness;
      C.TetherThickness = DefaultTetherThickness;
      C.TextScale = DefaultTextScale;
      C.TextHeight = DefaultTextHeight;
      C.SpreadThickness = DefaultSpreadThickness;
      C.SpreadTextScale = DefaultSpreadTextScale;
      C.SpreadTextHeight = DefaultSpreadTextHeight;
      C.HideBmrRadar = true;
    }
    ImGui.EndDisabled();
    ImGui.Separator();
  }

  private bool IsDefaultDisplay =>
    C.HideBmrRadar
    && C.Colors.All(x => DefaultColors.GetValueOrDefault(x.Key) == x.Value)
    && C.MarkerThickness == DefaultThickness
    && C.TetherThickness == DefaultTetherThickness
    && C.TextScale == DefaultTextScale
    && C.TextHeight == DefaultTextHeight
    && C.SpreadThickness == DefaultSpreadThickness
    && C.SpreadTextScale == DefaultSpreadTextScale
    && C.SpreadTextHeight == DefaultSpreadTextHeight;

  private void DrawSingleColor(string key, string name, string colorLabel)
  {
    ImGui.PushID(key);
    DrawName(name);
    DrawColor(key, colorLabel);
    ImGui.PopID();
  }

  private void DrawBackgroundAndText(string key, string name)
  {
    ImGui.PushID(key);
    DrawName(name);
    DrawColor($"{key}Bg", T("Background", "背景色"));
    ImGui.SameLine();
    DrawColor($"{key}Fg", T("Text color", "文字の色"));
    ImGui.PopID();
  }

  private static float NameWidth => Markers.Concat(Texts).Concat(Roles).Append(TetherName)
    .Max(x => ImGui.CalcTextSize(T(x.En, x.Ja)).X) + ImGui.GetStyle().ItemSpacing.X;

  private static void DrawName(string name)
  {
    var start = ImGui.GetCursorPosX();
    ImGuiEx.Text(name);
    ImGui.SameLine(start + NameWidth);
  }

  private void DrawColor(string key, string label)
  {
    var value = ImGui.ColorConvertU32ToFloat4(ColorOf(key));
    if (ImGui.ColorEdit4($"{label}##{key}", ref value, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf))
    {
      C.Colors[key] = ImGui.ColorConvertFloat4ToU32(value);
    }
  }

  private static void DrawSlider(string label, string id, ref float value, float min, float max)
  {
    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + NameWidth);
    ImGui.SetNextItemWidth(120f);
    ImGui.SliderFloat($"{label}##{id}", ref value, min, max, "%.1f");
  }

  private static string JobName(Job job)
  {
    foreach (var (j, en, ja) in JobList)
    {
      if (j == job) return T(en, ja);
    }
    return job.ToString();
  }
}
