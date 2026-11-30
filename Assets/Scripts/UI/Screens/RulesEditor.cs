using System.Collections.Generic;
using Photon.Pun;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Hashtable    = ExitGames.Client.Photon.Hashtable;
using PhotonPlayer = Photon.Realtime.Player;

/// <summary>
/// The lobby's game settings: a game mode picker (a button showing the mode; it opens a list of every mode as cards
/// with their descriptions: Justin, Nov 14, "clicking through every mode is inconvenient"), the mode's description, then its rules grouped by category,
/// each as a card with a − value + stepper (numbers, m:ss times) or a switch (on/off). Built from the mode's
/// <see cref="RuleSetting"/>s, so new rules appear without UI work. The host edits (values are clamped to the
/// rule's limits); everyone else sees the same live values, read-only. Values live in room properties.
/// </summary>
public class RulesEditor : MonoBehaviourPunCallbacks
{
    private sealed class Row
    {
        public RuleSetting Setting;
        public CanvasGroup Group;
        public UIStepper   Stepper;
        public UISwitch    Switch;
    }

    private readonly List<Row> rows = new();
    private readonly List<GameModeDefinition> modes = new();
    private Button modeButton;
    private TMP_Text modeButtonLabel;
    private UIModal modeModal;
    private readonly List<(string key, Image face)> modeCards = new();
    private TMP_Text description, hostNote;
    private RectTransform list;
    private string builtFor;
    private bool refreshing;

    private static bool IsHost => PhotonNetwork.IsMasterClient;

    /// <summary>True while a value is being typed (so Escape doesn't leave the lobby).</summary>
    public bool IsTyping
    {
        get
        {
            foreach (var row in rows)
                if (row.Stepper != null && row.Stepper.GetComponentInChildren<TMP_InputField>().isFocused) return true;
            return false;
        }
    }

    /// <param name="allowModeChange">False mid-match (pause menu): the mode is shown but can't change.</param>
    public static RulesEditor Create(RectTransform parent, bool allowModeChange = true)
    {
        var root = UIKit.Rect("Rules", parent);
        UIKit.Stretch(root);
        var editor = root.gameObject.AddComponent<RulesEditor>();
        editor.modeLocked = !allowModeChange;
        editor.Build();
        return editor;
    }

    private bool modeLocked;

    private void Build()
    {
        var theme = UITheme.Current;
        var top = UIKit.Rect("Mode", transform);
        top.anchorMin = new Vector2(0f, 1f);
        top.anchorMax = new Vector2(1f, 1f);
        top.pivot = new Vector2(0.5f, 1f);
        top.sizeDelta = new Vector2(0f, 150f);
        UIKit.VStack(top, 10f, null, TextAnchor.UpperLeft);

        var pickRow = UIKit.Rect("Pick", top);
        UIKit.HStack(pickRow, 16f, null, TextAnchor.MiddleLeft, expandHeight: false);
        UIKit.Size(pickRow, height: 60f);
        UIKit.Text(pickRow, "GAME MODE", 20f, UIKit.Font.Bold, theme.textMuted).textWrappingMode = TextWrappingModes.NoWrap;
        modes.AddRange(GameModeRegistry.Definitions);
        modeButton = UIKit.Button(pickRow, "Mode", UIKit.Style.Ghost, OpenModeList, 56f, 26f, "Mode Picker");
        UIKit.Size((RectTransform)modeButton.transform, 460f, 56f);
        modeButtonLabel = modeButton.GetComponentInChildren<TMP_Text>();
        hostNote = UIKit.Text(pickRow, "Only the host can change these.", 20f, UIKit.Font.Body, theme.textMuted);
        hostNote.textWrappingMode = TextWrappingModes.NoWrap;

        description = UIKit.Text(top, "", 22f, UIKit.Font.Body, theme.textMuted);
        UIKit.Size(description, height: 70f);

        var area = UIKit.Rect("List", transform);
        UIKit.Stretch(area, 0f, 0f, 160f, 0f);
        list = UIKit.ScrollList(area, 10f);
    }

    private void Start() => Rebuild();

    public override void OnEnable()
    {
        base.OnEnable();
        if (!PhotonNetwork.InRoom || builtFor == null) return;
        if (MatchRules.GameModeKey != builtFor) Rebuild(); else Refresh();
    }

    public override void OnRoomPropertiesUpdate(Hashtable changed)
    {
        if (changed.ContainsKey(RoomKeys.GameMode) && MatchRules.GameModeKey != builtFor) Rebuild();
        else Refresh();
    }

    public override void OnPlayerEnteredRoom(PhotonPlayer _)    => Refresh();
    public override void OnPlayerLeftRoom(PhotonPlayer _)       => Refresh();
    public override void OnMasterClientSwitched(PhotonPlayer _) => Refresh();

    private void OnModePicked(int index)
    {
        if (refreshing || index < 0 || index >= modes.Count) return;
        // Only the host chooses; anyone else marks it as what they'd like (LobbyVotes)
        if (!IsHost) { LobbyVotes.Toggle(LobbyVotes.Kind.Mode, modes[index].gameModeKey); return; }
        MatchRules.ApplyGameMode(modes[index], overwrite: true); // Every rule back to this mode's default
    }

    // ─── The mode list ────────────────────────────────────────────────────────

    // Every mode as a card (name + description) in a scrolling two-column grid, the current one highlighted; a click
    // picks it (host). Built the first time it opens, on the screen's own canvas, over whatever modal holds this editor
    private void OpenModeList()
    {
        if (modeLocked) return;   // Mid-match (the pause menu): shown, not browsable
        if (modeModal == null) BuildModeList();
        if (modeModal != null) modeModal.TitleText.text = IsHost ? "Choose a Game Mode" : "Game Modes: click one to show you'd like it";
        if (modeModal == null) return;
        foreach (var (key, face) in modeCards)
            face.color = key == MatchRules.GameModeKey ? UIKit.WithAlpha(UITheme.Current.secondary, 0.9f) : UITheme.Current.card;
        modeModal.transform.SetAsLastSibling();
        modeModal.Open();
    }

    // The groups, left to right: a heading, a line under it, and its colour (the cards' badges use it too)
    private static readonly (ModeCategory category, string title, string blurb)[] Columns =
    {
        (ModeCategory.Movement, "MOVEMENT", "Chase, hide and outrun with abilities"),
        (ModeCategory.Guns,     "GUNS",     "Shoot it out, with abilities on top"),
        (ModeCategory.Practice, "PRACTICE", "No objective: warm up and mess around"),
    };

    private static Color ColumnColor(ModeCategory category) => category switch
    {
        ModeCategory.Movement => UITheme.Current.cyan,
        ModeCategory.Guns     => UITheme.Current.pink,
        _                     => UITheme.Current.lime,
    };

    // Every mode as a card under its group (GameMode.Category), three columns side by side, each scrolling on its own
    // (Justin, Nov 16: "organise it: movement games, gun games…"). Each card has a picture slot on its left:
    // Resources/ModeIcons/{mode key} when that image exists, else a badge in the group's colour with the initials, so
    // pictures can be dropped in later with no code change
    private void BuildModeList()
    {
        var canvas = GetComponentInParent<Canvas>();
        if (canvas == null) return;
        var theme = UITheme.Current;
        modeModal = UIKit.Modal(canvas.rootCanvas.transform, "Choose a Game Mode", new Vector2(1560f, 880f));
        modeModal.NoFooter();

        var row = UIKit.Rect("Columns", modeModal.Body);
        UIKit.Stretch(row);
        UIKit.HStack(row, 24f, UIKit.Pad(8), TextAnchor.UpperLeft, expandHeight: true).childForceExpandWidth = true;

        foreach (var (category, title, blurb) in Columns)
        {
            var members = new List<int>();
            for (int i = 0; i < modes.Count; i++)
                if (GameModeRegistry.CategoryOf(modes[i].gameModeKey) == category) members.Add(i);
            if (members.Count == 0) continue;
            Color color = ColumnColor(category);

            var column = UIKit.Rect(title, row);
            UIKit.Size(column, flexWidth: 1f, flexHeight: 1f);
            UIKit.VStack(column, 6f, null, TextAnchor.UpperLeft).childForceExpandHeight = false;

            UIKit.OneLine(UIKit.Text(column, title, 34f, UIKit.Font.Display, color));
            var sub = UIKit.Text(column, blurb, 18f, UIKit.Font.Body, theme.textMuted);
            UIKit.OneLine(sub);
            var bar = UIKit.Panel(column, color, 3f, "Bar");
            UIKit.Size(bar, height: 5f);

            var listHost = UIKit.Rect("ListHost", column);
            UIKit.Size(listHost, flexHeight: 1f);
            var list = UIKit.ScrollList(listHost, 14f, UIKit.Pad(0, 10));

            foreach (int index in members) AddModeCard(list, modes[index], index, color);
        }
    }

    private void AddModeCard(Transform list, GameModeDefinition mode, int index, Color color)
    {
        var theme = UITheme.Current;
        var card = UIKit.Panel(list, theme.card, 18f, mode.gameModeName);
        UIKit.Size(card, height: 136f);
        UIKit.HStack(card.transform, 16f, UIKit.Pad(16, 14), TextAnchor.MiddleLeft, expandHeight: false);

        // The picture slot
        var picture = Resources.Load<Sprite>("ModeIcons/" + mode.gameModeKey);
        var slot = UIKit.Panel(card.transform, picture != null ? Color.white : UIKit.WithAlpha(color, 0.9f), 16f, "Picture");
        UIKit.Size(slot, 96f, 96f);
        if (picture != null)
        {
            slot.sprite = picture;
            slot.type = Image.Type.Simple;
            slot.preserveAspect = true;
        }
        else
        {
            var initials = UIKit.Text(slot.transform, Initials(mode.gameModeName), 36f, UIKit.Font.Display, theme.textDark);
            initials.alignment = TextAlignmentOptions.Center;
            UIKit.Stretch(initials.rectTransform);
        }

        var texts = UIKit.Rect("Texts", card.transform);
        UIKit.Size(texts, flexWidth: 1f);
        UIKit.VStack(texts, 2f, null, TextAnchor.MiddleLeft);
        UIKit.OneLine(UIKit.Text(texts, mode.gameModeName, 28f, UIKit.Font.Display, theme.text));
        var desc = UIKit.Text(texts, mode.description, 16f, UIKit.Font.Body, theme.textMuted);
        desc.overflowMode = TextOverflowModes.Ellipsis;
        desc.maxVisibleLines = 3;

        var button = card.gameObject.AddComponent<Button>();
        button.transition = Selectable.Transition.None;
        var fx = card.gameObject.AddComponent<UIButtonFx>();
        fx.HoverScale = 1.02f;
        fx.Face = card;
        fx.FaceColor = theme.card;
        fx.LipDepth = 0f;
        button.onClick.AddListener(() =>
        {
            OnModePicked(index);
            if (IsHost) modeModal.Close();   // Others stay to see everyone's marks
        });
        VoteBadge.Add(card, LobbyVotes.Kind.Mode, mode.gameModeKey);
        modeCards.Add((mode.gameModeKey, card));
    }

    // "Protect the President" -> "PP", "Free for All" -> "FA", "Tag" -> "TA"
    private static string Initials(string name)
    {
        var words = (name ?? "").Split(new[] { ' ', '&' }, System.StringSplitOptions.RemoveEmptyEntries);
        var big = new List<string>();
        foreach (var w in words) if (char.IsUpper(w[0]) || char.IsDigit(w[0])) big.Add(w);
        if (big.Count >= 2) return $"{big[0][0]}{big[big.Count - 1][0]}";
        string one = big.Count == 1 ? big[0] : name ?? "?";
        return one.Length >= 2 ? one.Substring(0, 2).ToUpperInvariant() : one.ToUpperInvariant();
    }

    // ─── Rows ─────────────────────────────────────────────────────────────────

    private void Rebuild()
    {
        if (!PhotonNetwork.InRoom) return;
        foreach (Transform child in list) Destroy(child.gameObject);
        rows.Clear();
        botStepper = null;

        builtFor = MatchRules.GameModeKey;
        var definition = GameModeRegistry.Find(builtFor);
        description.text = definition != null ? definition.description : "";
        var settings = definition != null && definition.settings != null ? definition.settings : new RuleSetting[0];

        if (settings.Length == 0)
            UIKit.Text(list, "This mode has nothing to change. Just play!", 26f, UIKit.Font.Bold, UITheme.Current.textMuted,
                TextAlignmentOptions.Center);

        string category = null;
        foreach (var setting in settings)
        {
            if (string.IsNullOrEmpty(setting.roomPropertyKey)) continue;
            if (!string.IsNullOrEmpty(setting.category) && setting.category != category)
            {
                category = setting.category;
                var header = UIKit.Text(list, category.ToUpperInvariant(), 22f, UIKit.Font.Display, UITheme.Current.primary);
                UIKit.Size(header, height: 44f);
                if (category == "Bots") MakeBotCountRow();
            }
            rows.Add(MakeRow(setting));
        }
        Refresh();
        relayoutFrames = 2;
    }

    private int relayoutFrames;

    private void LateUpdate()
    {
        if (relayoutFrames <= 0) return;
        relayoutFrames--;
        UIKit.Relayout((RectTransform)transform);
    }

    private Row MakeRow(RuleSetting s)
    {
        string unit = s.fieldType == RuleSetting.FieldType.Time || string.IsNullOrEmpty(s.unit) ? null : s.unit;
        string hint = s.fieldType == RuleSetting.FieldType.Toggle ? null
                    : s.fieldType == RuleSetting.FieldType.Time ? $"{Format(s, s.minValue)} to {Format(s, s.maxValue)}"
                    : $"{Format(s, s.minValue)} to {Format(s, s.maxValue)}{(unit != null ? " " + unit : "")}";
        var card = UIKit.Row(list, s.displayName, hint, 80f);
        var row = new Row { Setting = s, Group = card.gameObject.AddComponent<CanvasGroup>() };

        if (s.fieldType == RuleSetting.FieldType.Toggle)
        {
            row.Switch = UIKit.Switch(card, s.defaultValue > 0f, on =>
            {
                if (!refreshing && IsHost) NetProps.SetRoom(s.roomPropertyKey, on);
            });
        }
        else
        {
            float step = s.fieldType == RuleSetting.FieldType.Time ? (s.maxValue >= 600f ? 30f : 5f)
                       : s.wholeNumbers ? (s.maxValue - s.minValue >= 100f ? 5f : 1f) : 0.1f;
            row.Stepper = UIKit.Stepper(card, s.defaultValue, step, v => Format(s, v) + (unit == "%" ? "%" : ""),
                text => Parse(s, text), v => Commit(row, v), 280f);
        }
        return row;
    }

    // How many bots are in the match: the host adds or removes them here (lobby settings, pause menu, a level opened
    // straight from the editor), as well as with the lobby's + Add Bot
    private UIStepper botStepper;

    private void MakeBotCountRow()
    {
        var card = UIKit.Row(list, "Bots in the Match", "They fill seats: up to 12 with the people", 80f);
        botStepper = UIKit.Stepper(card, BotRoster.Count, 1f, v => $"{v:0}", text => float.TryParse(text, out float f) ? f : (float?)null,
            v =>
            {
                if (refreshing || !IsHost) { Refresh(); return; }
                int want = Mathf.Clamp(Mathf.RoundToInt(v), 0, RoomFactory.MaxPlayers - (PhotonNetwork.CurrentRoom?.PlayerCount ?? 1));
                for (int i = BotRoster.Count; i < want; i++) if (!BotRoster.Add()) break;
                for (int i = BotRoster.Count; i > want; i--) BotRoster.RemoveNewest();
                botStepper.SetWithoutNotify(want);
            }, 280f);
    }

    private void Commit(Row row, float value)
    {
        if (refreshing || !IsHost) { Refresh(); return; }
        var s = row.Setting;
        value = s.Clamp(value, Participants.Count);
        NetProps.SetRoom(s.roomPropertyKey, value);
        row.Stepper.SetWithoutNotify(value); // The clamped value straight away
    }

    private void Refresh()
    {
        if (!PhotonNetwork.InRoom) return;
        refreshing = true;

        int index = modes.FindIndex(m => m.gameModeKey == MatchRules.GameModeKey);
        if (index >= 0 && modeButtonLabel != null)
            modeButtonLabel.text = modes[index].gameModeName;   // Plain text: the fonts lack arrow glyphs
        modeButton.interactable = !modeLocked;   // Everyone can browse; only the host's click changes it
        hostNote.gameObject.SetActive(!IsHost || modeLocked);
        if (modeLocked) hostNote.text = "The mode is set for this match.";

        if (botStepper != null)
        {
            botStepper.SetWithoutNotify(BotRoster.Count);
            botStepper.Interactable = IsHost;
        }
        foreach (var row in rows)
        {
            var s = row.Setting;
            if (row.Switch != null) row.Switch.SetWithoutNotify(NetProps.Room(s.roomPropertyKey, s.defaultValue > 0f));
            if (row.Stepper != null) row.Stepper.SetWithoutNotify(NetProps.Room(s.roomPropertyKey, s.defaultValue));

            bool enabled = string.IsNullOrEmpty(s.enabledByKey) || NetProps.Room(s.enabledByKey, false);
            row.Group.alpha = enabled ? 1f : 0.45f;
            bool editable = IsHost && enabled;
            if (row.Switch != null) row.Switch.interactable = editable;
            if (row.Stepper != null) row.Stepper.Interactable = editable;
        }
        refreshing = false;
    }

    private static string Format(RuleSetting s, float value) => FormatValue(s, value);

    private static float? Parse(RuleSetting s, string text)
    {
        text = text.Replace("%", "").Trim();
        if (s.fieldType == RuleSetting.FieldType.Time)
            return TryParseTime(text, out float seconds) ? seconds : null;
        return float.TryParse(text, out float value) ? value : null;
    }

    // ─── Values ───────────────────────────────────────────────────────────────

    /// <summary>A rule value as shown: m:ss for times, whole or two-decimal numbers otherwise.</summary>
    public static string FormatValue(RuleSetting s, float value)
    {
        if (s.fieldType == RuleSetting.FieldType.Time)
        {
            int total = Mathf.Max(0, Mathf.RoundToInt(value));
            return $"{total / 60}:{total % 60:D2}";
        }
        return s.wholeNumbers ? Mathf.RoundToInt(value).ToString() : value.ToString("0.##");
    }

    /// <summary>Accepts "m:ss" or plain seconds.</summary>
    public static bool TryParseTime(string text, out float seconds)
    {
        seconds = 0f;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] parts = text.Trim().Split(':');
        if (parts.Length == 1) return float.TryParse(parts[0], out seconds);
        if (parts.Length == 2 && int.TryParse(parts[0], out int m) && int.TryParse(parts[1], out int s))
        {
            seconds = m * 60 + Mathf.Clamp(s, 0, 59);
            return true;
        }
        return false;
    }
}
