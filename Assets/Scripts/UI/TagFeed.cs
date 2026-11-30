using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// A quiet feed in the top right for tags and falls (Justin, Nov 29: the big centre banner was too much): "Waddles
/// tagged Pickles · 3 left", names in their role colours, fading out after a few seconds, five at most. Where the gun
/// modes' kill feed sits (chase modes have none). Its own canvas, made on first use.
/// </summary>
public class TagFeed : MonoBehaviour
{
    private static TagFeed instance;
    private RectTransform stack;
    private readonly List<(CanvasGroup group, float born)> lines = new();
    private const float Life = 5f;

    public static void Post(string text)
    {
        if (instance == null)
        {
            var go = new GameObject("Tag Feed");
            instance = go.AddComponent<TagFeed>();
            instance.Build();
        }
        instance.Add(text);
    }

    private void Build()
    {
        var canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 30;
        var scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        stack = UIKit.Rect("Lines", (RectTransform)transform);
        stack.anchorMin = stack.anchorMax = stack.pivot = new Vector2(1f, 1f);
        stack.anchoredPosition = new Vector2(-32f, -180f);
        stack.sizeDelta = new Vector2(560f, 320f);
        var layout = UIKit.VStack(stack, 6f, null, TextAnchor.UpperRight);
        layout.childForceExpandWidth = false;
        layout.childControlWidth = true;
    }

    private void Add(string text)
    {
        var bg = UIKit.Panel(stack, new Color(0.05f, 0.06f, 0.1f, 0.6f), 12f, "Line");
        bg.raycastTarget = false;
        var fit = bg.gameObject.AddComponent<ContentSizeFitter>();
        fit.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        var row = bg.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.padding = new RectOffset(14, 14, 6, 6);
        row.childControlWidth = row.childControlHeight = true;
        var label = UIKit.Text(bg.transform, text, 20f, UIKit.Font.Bold, Color.white, TextAlignmentOptions.MidlineRight);
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.raycastTarget = false;
        var group = bg.gameObject.AddComponent<CanvasGroup>();
        lines.Add((group, Time.unscaledTime));
        while (lines.Count > 5) { Destroy(lines[0].group.gameObject); lines.RemoveAt(0); }
    }

    private void Update()
    {
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            var (group, born) = lines[i];
            float age = Time.unscaledTime - born;
            if (group == null || age > Life) { if (group != null) Destroy(group.gameObject); lines.RemoveAt(i); continue; }
            group.alpha = Mathf.Clamp01(age / 0.2f) * Mathf.Clamp01((Life - age) / 0.6f);
        }
    }

    private void OnDestroy() { if (instance == this) instance = null; }

    /// <summary>A name in its role colour.</summary>
    public static string Name(Photon.Realtime.Player p) =>
        p == null ? "?" : $"<color=#{ColorUtility.ToHtmlStringRGB(PlayerRoles.Color(PlayerRoles.Get(p)))}>{p.NickName}</color>";
}
