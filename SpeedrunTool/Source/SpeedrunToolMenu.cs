using Celeste.Mod.Core;
using Celeste.Mod.SpeedrunTool.DeathStatistics;
using Celeste.Mod.SpeedrunTool.Message;
using Celeste.Mod.SpeedrunTool.Other;
using Celeste.Mod.SpeedrunTool.RoomTimer;
using FMOD.Studio;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Celeste.Mod.SpeedrunTool;

public static class SpeedrunToolMenu {
    private static readonly Regex RegexFormatName = new(@"([a-z])([A-Z])", RegexOptions.Compiled);
    private static List<EaseInSubMenu> options;

    public static void Create(TextMenu menu, bool inGame, EventInstance snapshot) {
        // basically same as EverestModule.CreateModMenuSectionHeader
        menu.Add(new TextMenu.SubHeader(DialogIds.SpeedrunTool.DialogCleanOrNull() + " | v." + SpeedrunToolModule.Instance.Metadata.VersionString));

        menu.OnClose += () => options = null;
        menu.Add(new OnOffSearchExt(Dialog.Clean(DialogIds.Enabled), ModSettings.Enabled, "speedrun tool").Change(value => {
            ModSettings.Enabled = value;
            foreach (EaseInSubMenu item in options) {
                item.FadeVisible = value;
            }

            if (!value) {
                RoomTimerManager.ClearPbTimes();
            }
        }));
        CreateOptions(menu, inGame);
        foreach (EaseInSubMenu item in options) {
            menu.Add(item);
        }
    }

    private class OnOffSearchExt(string label, bool on, string searchLabel) : TextMenu.OnOff(label, on) {

        public string SearchRawLabel = searchLabel;

        // 使得 OuiModOptions.AddSearchBox 哪怕在中文环境下也能用 speedrun tool 搜到 SRT
        public override string SearchLabel() => SearchRawLabel;
    }

    private static IEnumerable<KeyValuePair<TEnum, string>> CreateEnumerableOptions<TEnum>()
        where TEnum : struct, IComparable, IFormattable, IConvertible {
        List<KeyValuePair<TEnum, string>> results = new();
        foreach (TEnum value in Enum.GetValues(typeof(TEnum))) {
            results.Add(new KeyValuePair<TEnum, string>(value, value.DialogClean()));
        }

        return results;
    }

    public static string DialogClean<TEnum>(this TEnum @enum) where TEnum : struct, IComparable, IFormattable, IConvertible {
        return Dialog.Clean(DialogIds.Prefix + RegexFormatName.Replace(@enum.ToString(), "$1_$2").ToUpper());
    }

    private static void AddDescription(TextMenu.Item subMenuItem, TextMenuExt.SubMenu subMenu, TextMenu containingMenu, string description) {
        description = description.Replace("\\n", "\n");
        TextMenuExt.EaseInSubHeaderExt descriptionText = new(description, false, containingMenu) {
            TextColor = Color.Gray,
            HeightExtra = 0f
        };

        subMenu.Add(descriptionText);

        subMenuItem.OnEnter += () => descriptionText.FadeVisible = true;
        subMenuItem.OnLeave += () => descriptionText.FadeVisible = false;
    }

    private static void CreateOptions(TextMenu menu, bool inGame) {
        options = [
            CreateRoomTimer(),
            CreateState(menu),
            CreateDeathStatistics(),
            CreateMoreOptions(),
        ];
    }

    private static EaseInSubMenu CreateRoomTimer() {
        return new EaseInSubMenu(Dialog.Clean(DialogIds.RoomTimer), false).With(subMenu => {
            subMenu.Add(new EnumerableSliderCompact<RoomTimerType>(Dialog.Clean(DialogIds.Enabled),
                CreateEnumerableOptions<RoomTimerType>(), ModSettings.RoomTimerType).Change(RoomTimerManager.SwitchRoomTimer));

            subMenu.Add(new TextMenuExt.IntSlider(Dialog.Clean(DialogIds.NumberOfRooms), 1, 99, ModSettings.NumberOfRooms).Change(i =>
                ModSettings.NumberOfRooms = i));

            subMenu.Add(new EnumerableSliderCompact<EndPoint.SpriteStyle>(Dialog.Clean(DialogIds.EndPointStyle),
                CreateEnumerableOptions<EndPoint.SpriteStyle>(), ModSettings.EndPointStyle).Change(value => {
                    ModSettings.EndPointStyle = value;
                    EndPoint.AllResetSprite();
                }));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.TimeSummitFlag), ModSettings.TimeSummitFlag).Change(b =>
                ModSettings.TimeSummitFlag = b));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.TimeHeartCassette), ModSettings.TimeHeartCassette).Change(b =>
                ModSettings.TimeHeartCassette = b));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.AutoTurnOffRoomTimer), ModSettings.AutoResetRoomTimer).Change(b =>
                ModSettings.AutoResetRoomTimer = b));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.DisplayRoomGold), ModSettings.DisplayRoomGold).Change(b =>
                ModSettings.DisplayRoomGold = b));

            subMenu.Add(new TextMenuExt.EnumerableSlider<RoomTimerExportType>(Dialog.Clean(DialogIds.RoomTimerExportType),
                CreateEnumerableOptions<RoomTimerExportType>(), ModSettings.RoomTimerExportType).Change(value => {
                    ModSettings.RoomTimerExportType = value;
                }));
        });
    }

    private static EaseInSubMenu CreateState(TextMenu menu) {
        return new EaseInSubMenu(Dialog.Clean(DialogIds.State), false).With(subMenu => {
            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.AutoLoadStateAfterDeath), ModSettings.AutoLoadStateAfterDeath).Change(b =>
                ModSettings.AutoLoadStateAfterDeath = b));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.AutoClearStateOnScreenTransition), ModSettings.AutoClearStateOnScreenTransition)
                .Change(b =>
                    ModSettings.AutoClearStateOnScreenTransition = b));

            TextMenu.Item autoClearOnSceneSwitch;
            subMenu.Add(autoClearOnSceneSwitch = new TextMenu.OnOff(Dialog.Clean(DialogIds.AutoClearStateOnSceneSwitch), ModSettings.AutoClearStateOnSceneSwitch)
                .Change(b =>
                    ModSettings.AutoClearStateOnSceneSwitch = b));
            AddDescription(autoClearOnSceneSwitch, subMenu, menu, Dialog.Clean(DialogIds.AutoClearStateOnSceneSwitchDescription));

            subMenu.Add(new EnumerableSliderCompact<FreezeAfterSaveLoadStateType>(Dialog.Clean(DialogIds.FreezeAfterSaveLoadState),
                CreateEnumerableOptions<FreezeAfterSaveLoadStateType>(),
                ModSettings.FreezeAfterLoadStateType).Change(b =>
                ModSettings.FreezeAfterLoadStateType = b));

            TextMenu.Item transition;
            subMenu.Add(transition = new EnumerableSliderCompact<SaveLoadTransitionType>(
                Dialog.Clean(DialogIds.SaveLoadTransition),
                CreateEnumerableOptions<SaveLoadTransitionType>(),
                ModSettings.SaveLoadTransition).Change(b => ModSettings.SaveLoadTransition = b));
            AddDescription(transition, subMenu, menu, Dialog.Clean(DialogIds.SaveLoadTransitionDescription));

            TextMenu.Item transitionSpeed;
            subMenu.Add(transitionSpeed = new EnumerableSliderCompact<ScreenWipeSpeedType>(
                Dialog.Clean(DialogIds.TransitionSpeed),
                CreateEnumerableOptions<ScreenWipeSpeedType>(),
                ModSettings.ScreenWipeSpeed).Change(b => ModSettings.ScreenWipeSpeed = b));
            AddDescription(transitionSpeed, subMenu, menu, Dialog.Clean(DialogIds.TransitionSpeedDescription));

            TextMenu.Item preCloneMode;
            subMenu.Add(preCloneMode = new EnumerableSliderCompact<PreCloneMode>(Dialog.Clean(DialogIds.PreCloneMode),
                CreateEnumerableOptions<PreCloneMode>(),
                ModSettings.PreCloneMode).Change(b => {
                    ModSettings.PreCloneMode = b;
                    ModSettings.ApplyPreCloneMode();
                }));
            AddDescription(preCloneMode, subMenu, menu, Dialog.Clean(DialogIds.PreCloneModeDescription));

            TextMenu.Item gcAfterClear;
            subMenu.Add(gcAfterClear = new TextMenu.OnOff(Dialog.Clean(DialogIds.GcAfterClearState), ModSettings.GcAfterClearState).Change(b =>
                ModSettings.GcAfterClearState = b));
            AddDescription(gcAfterClear, subMenu, menu, Dialog.Clean(DialogIds.GcClearDescription));

            TextMenu.Item saveTimeAndDeaths;
            subMenu.Add(saveTimeAndDeaths = new TextMenu.OnOff(Dialog.Clean(DialogIds.SaveTimeAndDeaths), ModSettings.SaveTimeAndDeaths).Change(b =>
                ModSettings.SaveTimeAndDeaths = b));
            AddDescription(saveTimeAndDeaths, subMenu, menu, Dialog.Clean(DialogIds.SaveTimeAndDeathsDescription));


            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.SaveExtendedVariants), ModSettings.SaveExtendedVariants).Change(b =>
                ModSettings.SaveExtendedVariants = b));

            TextMenu.Item allowUnsafeLuaSavestates;
            subMenu.Add(allowUnsafeLuaSavestates = new TextMenu.OnOff(Dialog.Clean(DialogIds.AllowUnsafeLuaSavestates), ModSettings.AllowUnsafeLuaSavestates).Change(b =>
                ModSettings.AllowUnsafeLuaSavestates = b));
            AddDescription(allowUnsafeLuaSavestates, subMenu, menu, Dialog.Clean(DialogIds.AllowUnsafeLuaSavestatesDescription));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.AllowStateDuringDeath), ModSettings.AllowStateDuringDeath).Change(b =>
                ModSettings.AllowStateDuringDeath = b));

            TextMenu.Item clearOnHotReload;
            subMenu.Add(clearOnHotReload = new TextMenu.OnOff(Dialog.Clean(DialogIds.ClearStateOnHotReload), ModSettings.ClearStateOnHotReload).Change(
                b => ModSettings.ClearStateOnHotReload = b));
            AddDescription(clearOnHotReload, subMenu, menu, Dialog.Clean(DialogIds.ClearStateOnHotReloadTip));

            TextMenu.Item showProgress;
            subMenu.Add(showProgress = new TextMenu.OnOff(Dialog.Clean(DialogIds.ShowProgress), ModSettings.ShowProgress).Change(b =>
                ModSettings.ShowProgress = b));
            AddDescription(showProgress, subMenu, menu, Dialog.Clean(DialogIds.ShowProgressDescription));

            TextMenu.Item noMessageAfterSaveLoad;
            subMenu.Add(noMessageAfterSaveLoad = new TextMenu.OnOff(Dialog.Clean(DialogIds.NoMessageAfterSaveLoad), ModSettings.NoMessageAfterSaveLoad).Change(b =>
                ModSettings.NoMessageAfterSaveLoad = b));
            AddDescription(noMessageAfterSaveLoad, subMenu, menu, Dialog.Clean(DialogIds.NoMessageAfterSaveLoadDescription));

        });
    }

    private static EaseInSubMenu CreateDeathStatistics() {
        return new EaseInSubMenu(Dialog.Clean(DialogIds.DeathStatistics), false).With(subMenu => {
            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.Enabled), ModSettings.DeathStatistics).Change(b =>
                ModSettings.DeathStatistics = b));

            subMenu.Add(new TextMenu.Slider(
                DialogIds.MaxNumberOfDeathData.DialogClean(),
                value => (value * 10).ToString(),
                1,
                9,
                ModSettings.MaxNumberOfDeathData
            ).Change(i => ModSettings.MaxNumberOfDeathData = i));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.ShowDeathMark), ModSettings.ShowDeathMark).Change(b =>
                ModSettings.ShowDeathMark = b));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.ShowDeathPlayback), ModSettings.ShowDeathPlayback).Change(b =>
                ModSettings.ShowDeathPlayback = b));

            subMenu.Add(new TextMenu.Button(Dialog.Clean(DialogIds.CheckDeathStatistics)).Pressed(() => {
                subMenu.Focused = false;
                DeathStatisticsUi buttonConfigUi = new() { OnClose = () => subMenu.Focused = true };
                Engine.Scene.Add(buttonConfigUi);
                Engine.Scene.OnEndOfFrame += () => Engine.Scene.Entities.UpdateLists();
            }));
        });
    }

    private static EaseInSubMenu CreateMoreOptions() {
        return new EaseInSubMenu(Dialog.Clean(DialogIds.MoreOptions), false).With(subMenu => {
            subMenu.Add(new EnumerableSliderCompact<TeleportRoomCategory>(Dialog.Clean(DialogIds.TeleportRoomCategory),
                CreateEnumerableOptions<TeleportRoomCategory>(),
                ModSettings.TeleportRoomCategory).Change(b => ModSettings.TeleportRoomCategory = b));

            subMenu.Add(new TextMenuExt.IntSlider(Dialog.Clean(DialogIds.RespawnSpeed), 1, 9, ModSettings.RespawnSpeed).Change(i =>
                ModSettings.RespawnSpeed = i));

            subMenu.Add(new TextMenuExt.IntSlider(Dialog.Clean(DialogIds.RestartChapterSpeed), 1, 9, ModSettings.RestartChapterSpeed).Change(i =>
                ModSettings.RestartChapterSpeed = i));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.SkipRestartChapterScreenWipe), ModSettings.SkipRestartChapterScreenWipe).Change(
                b => ModSettings.SkipRestartChapterScreenWipe = b));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.AllowPauseDuringDeath), ModSettings.AllowPauseDuringDeath).Change(b =>
                ModSettings.AllowPauseDuringDeath = b));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.MuteInBackground), ModSettings.MuteInBackground).Change(b =>
                ModSettings.MuteInBackground = b));

            subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.FixCoreRefillDashAfterTeleport), ModSettings.FixCoreRefillDashAfterTeleport)
                .Change(b => ModSettings.FixCoreRefillDashAfterTeleport = b));

            if (SaveLoad.ThirdPartySupport.EmoteModUtils.Installed) {
                subMenu.Add(new TextMenu.OnOff(Dialog.Clean(DialogIds.EmoteModPULP), ModSettings.EmoteModPULP).Change(b => ModSettings.EmoteModPULP = b));
            }

            subMenu.Add(new EnumerableSliderCompact<PopupMessageStyle>(Dialog.Clean(DialogIds.PopupMessageStyle),
                CreateEnumerableOptions<PopupMessageStyle>(), ModSettings.PopupMessageStyle).Change(value => {
                    ModSettings.PopupMessageStyle = value;
                }));

            subMenu.Add(new EnumerableSliderCompact<SpeedrunType>(Dialog.Clean(DialogIds.EnableTimerOnAreaComplete),
                CreateEnumerableOptions<SpeedrunType>(), ModSettings.AreaCompleteEnableTimerType).Change(value => {
                    ModSettings.AreaCompleteEnableTimerType = value;
                }));

            subMenu.Add(
                new TextMenu.OnOff(Dialog.Clean(DialogIds.Hotkeys), ModSettings.Hotkeys).Change(b =>
                    ModSettings.Hotkeys = b));

            subMenu.Add(new TextMenu.Button(Dialog.Clean(DialogIds.HotkeysConfig)).Pressed(() => {
                // 修复：在 overworld 界面 hot reload 之后打开按键设置菜单游戏崩溃
                if (Engine.Scene.Tracker.Entities is { } entities) {
                    Type type = typeof(HotkeyConfigUi);
                    if (!entities.ContainsKey(type)) {
                        entities[type] = [];
                    }
                }

                subMenu.Focused = false;
                HotkeyConfigUi hotkeyConfigUi = new() { OnClose = () => subMenu.Focused = true };
                Engine.Scene.Add(hotkeyConfigUi);
                Engine.Scene.OnEndOfFrame += () => Engine.Scene.Entities.UpdateLists();
            }));
        });
    }
}

internal class EaseInSubMenu : TextMenuExt.SubMenu {
    public bool FadeVisible { get; set; }
    private float alpha;
    private float unEasedAlpha;
    private readonly MTexture icon;

    public EaseInSubMenu(string label, bool enterOnSelect) : base(label, enterOnSelect) {
        alpha = unEasedAlpha = ModSettings.Enabled ? 1f : 0f;
        FadeVisible = Visible = ModSettings.Enabled;
        icon = GFX.Gui["downarrow"];
    }

    public override float Height() => MathHelper.Lerp(-Container.ItemSpacing, base.Height(), alpha);

    public override void Update() {
        base.Update();
        HandlePageKeys();

        float targetAlpha = FadeVisible ? 1 : 0;
        if (Math.Abs(unEasedAlpha - targetAlpha) > 0.001f) {
            unEasedAlpha = Calc.Approach(unEasedAlpha, targetAlpha, Engine.RawDeltaTime * 3f);
            alpha = FadeVisible ? Ease.SineOut(unEasedAlpha) : Ease.SineIn(unEasedAlpha);
        }

        Visible = alpha != 0;
    }

    private void HandlePageKeys() {
        if (!Focused || !ItemsVisible) {
            return;
        }

        if (CoreModule.Settings.MenuPageDown.Pressed) {
            PageSelection(1);
            CoreModule.Settings.MenuPageDown.ConsumePress();
        }
        else if (CoreModule.Settings.MenuPageUp.Pressed) {
            PageSelection(-1);
            CoreModule.Settings.MenuPageUp.ConsumePress();
        }
    }

    private void PageSelection(int direction) {
        if (Current is null) {
            return;
        }

        int boundary = direction > 0 ? LastPossibleSelection : FirstPossibleSelection;
        if (Selection == boundary) {
            return;
        }

        Current.OnLeave?.Invoke();
        float startY = GetYOffsetOf(Current);
        while (Selection != boundary &&
               (direction > 0
                   ? GetYOffsetOf(Current) < startY + 1080f
                   : GetYOffsetOf(Current) > startY - 1080f)) {
            MoveSelection(direction);
        }

        Audio.Play(direction > 0 ? "event:/ui/main/rollover_down" : "event:/ui/main/rollover_up");
        Current?.OnEnter?.Invoke();
    }

    public override void Render(Vector2 position, bool highlighted) {
        Vector2 top = new(position.X, position.Y - (Height() / 2));

        float currentAlpha = Container.Alpha * alpha;
        Color color = Disabled ? Color.DarkSlateGray : ((highlighted ? Container.HighlightColor : Color.White) * currentAlpha);
        Color strokeColor = Color.Black * (currentAlpha * currentAlpha * currentAlpha);

        bool unCentered = Container.InnerContent == TextMenu.InnerContentMode.TwoColumn && !AlwaysCenter;

        Vector2 titlePosition = top + (Vector2.UnitY * TitleHeight / 2) + (unCentered ? Vector2.Zero : new Vector2(Container.Width * 0.5f, 0f));
        Vector2 justify = unCentered ? new Vector2(0f, 0.5f) : new Vector2(0.5f, 0.5f);
        Vector2 iconJustify = unCentered
            ? new Vector2(ActiveFont.Measure(Label).X + icon.Width, 5f)
            : new Vector2(ActiveFont.Measure(Label).X / 2 + icon.Width, 5f);
        DrawIcon(titlePosition, iconJustify, true, Items.Count < 1 ? Color.DarkSlateGray : color, alpha);
        ActiveFont.DrawOutline(Label, titlePosition, justify, Vector2.One, color, 2f, strokeColor);

        if (Focused && ease > 0.9f) {
            Vector2 menuPosition = new(top.X + ItemIndent, top.Y + TitleHeight + ItemSpacing);
            RecalculateSize();
            foreach (TextMenu.Item item in Items) {
                if (item.Visible) {
                    float height = item.Height();
                    Vector2 itemPosition = menuPosition + new Vector2(0f, height * 0.5f + item.SelectWiggler.Value * 8f);
                    if (itemPosition.Y + height * 0.5f > 0f && itemPosition.Y - height * 0.5f < Engine.Height) {
                        item.Render(itemPosition, Focused && Current == item);
                    }

                    menuPosition.Y += height + ItemSpacing;
                }
            }
        }
    }

    private void DrawIcon(Vector2 position, Vector2 justify, bool outline, Color color, float scale) {
        if (outline) {
            icon.DrawOutlineCentered(position + justify, color, scale);
        }
        else {
            icon.DrawCentered(position + justify, color, scale);
        }
    }
}

internal class EnumerableSliderCompact<T> : TextMenuExt.EnumerableSlider<T> {
    public EnumerableSliderCompact(string label, IEnumerable<KeyValuePair<T, string>> options, T startValue) : base(label, options, startValue) { }

    public override float RightWidth() {
        List<string> list = Values.Select(val => val.Item1).ToList();
        if (!cachedRightWidthContent.SequenceEqual(list)) {
            float width = 0.0f;
            foreach (Tuple<string, T> tuple in Values) {
                // scaling 80%, corresponding to the size of the rendered font
                width = Math.Max(width, ActiveFont.Measure(tuple.Item1).X * 0.8f);
            }

            cachedRightWidth = width + 140;
            cachedRightWidthContent = list;
        }

        return cachedRightWidth;
    }
}
