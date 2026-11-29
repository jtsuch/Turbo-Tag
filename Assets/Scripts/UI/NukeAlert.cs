using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// A card on the left side of the screen while a Nuke is counting down (Justin, Nov 29): "NUKE 00:07" in red with
/// how far away it is, popping in when one is placed and blinking in the last seconds. The soonest one is shown,
/// with "+n more" if there are several. Made by the first <see cref="NukeSequence"/> in a level; its own canvas.
/// </summary>
public class NukeAlert : MonoBehaviour
{
    private static NukeAlert instance;
    private static readonly Color Red = new(1f, 0.16f, 0.12f);

    private RectTransform card;
    private CanvasGroup group;
    private TMP_Text text;
    private float shown, popAt = -10f;
    private NukeSequence last;

    public static void Ensure()
    {
        if (instance != null) return;
        var go = new GameObject("Nuke Alert");
        instance = go.AddComponent<NukeAlert>();
        instance.Build();
    }

    private void Build()
    {
        var canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 40;
        var scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        card = new GameObject("Card", typeof(RectTransform), typeof(Image), typeof(CanvasGroup)).GetComponent<RectTransform>();
        card.SetParent(transform, false);
        card.anchorMin = card.anchorMax = card.pivot = new Vector2(0f, 0.5f);
        card.anchoredPosition = new Vector2(32f, 140f);
        card.sizeDelta = new Vector2(300f, 86f);
        var back = card.GetComponent<Image>();
        back.color = new Color(0.1f, 0.02f, 0.02f, 0.85f);
        back.raycastTarget = false;
        group = card.GetComponent<CanvasGroup>();
        group.alpha = 0f;
        group.blocksRaycasts = false;

        var stripe = new GameObject("Stripe", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        stripe.SetParent(card, false);
        stripe.anchorMin = Vector2.zero;
        stripe.anchorMax = new Vector2(0f, 1f);
        stripe.pivot = new Vector2(0f, 0.5f);
        stripe.sizeDelta = new Vector2(8f, 0f);
        var stripeImage = stripe.GetComponent<Image>();
        stripeImage.color = Red;
        stripeImage.raycastTarget = false;

        var label = new GameObject("Text", typeof(RectTransform)).GetComponent<RectTransform>();
        label.SetParent(card, false);
        label.anchorMin = Vector2.zero;
        label.anchorMax = Vector2.one;
        label.offsetMin = new Vector2(24f, 6f);
        label.offsetMax = new Vector2(-12f, -6f);
        text = label.gameObject.AddComponent<TextMeshProUGUI>();
        text.font = UIKit.FontAsset(UIKit.Font.Bold);
        text.fontSize = 34f;
        text.color = Red;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.raycastTarget = false;
        card.gameObject.SetActive(false);
    }

    private void Update()
    {
        NukeSequence soonest = null;
        int count = 0;
        foreach (var nuke in NukeSequence.Live)
        {
            if (nuke == null || !nuke.Counting) continue;
            count++;
            if (soonest == null || nuke.TimeLeft < soonest.TimeLeft) soonest = nuke;
        }
        if (soonest != null && soonest != last) popAt = Time.unscaledTime;   // A new one: pop
        last = soonest;

        shown = Mathf.MoveTowards(shown, soonest != null ? 1f : 0f, Time.unscaledDeltaTime * 5f);
        bool visible = shown > 0f;
        if (card.gameObject.activeSelf != visible) card.gameObject.SetActive(visible);
        if (!visible) return;

        float pop = Mathf.Clamp01((Time.unscaledTime - popAt) / 0.3f);
        card.localScale = Vector3.one * (1f + 0.25f * (1f - pop) * (1f - pop));
        card.anchoredPosition = new Vector2(Mathf.Lerp(-320f, 32f, shown * shown * (3f - 2f * shown)), 140f);
        group.alpha = shown;
        if (soonest == null) return;

        float left = soonest.TimeLeft;
        int seconds = Mathf.CeilToInt(left);
        bool blink = left <= soonest.FastBelow && Mathf.Repeat(left, 0.5f) < 0.2f;
        text.alpha = blink ? 0.4f : 1f;
        string far = "";
        var local = Player.Local;
        if (local != null) far = $"{Vector3.Distance(local.transform.position, soonest.transform.position):0} m away";
        if (count > 1) far += (far.Length > 0 ? "   " : "") + $"+{count - 1} more";
        text.text = $"NUKE  <mspace=0.6em>{seconds / 60:00}:{seconds % 60:00}</mspace>\n<size=55%><color=#FFD0C8>{far}</color></size>";
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }
}
