using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// Wires the HUD built by GameAssetGenerator to GameManager and plays its small UI animations.
public class GameHUDController : MonoBehaviour
{
    [Serializable]
    public class BoosterCard
    {
        public Button button;
        public Image badge;
        public TMP_Text badgeText;
        public Image highlight;
    }

    [Header("Top bar")]
    public Button restartButton;
    public Button pauseButton;
    public TMP_Text levelText, coinText;

    [Header("Boosters")]
    public RectTransform boosterBar;
    public BoosterCard vipCard;
    public BoosterCard sortCard;
    public BoosterCard shuffleCard;
    public Color countBadgeColor = new Color(1f, 0.54f, 0.12f);
    public Color plusBadgeColor = new Color(0.24f, 0.82f, 0.35f);

    [Header("Popups")]
    public TMP_Text toastText;
    public GameObject victoryPanel, losePanel, pausePanel;
    public TMP_Text victoryTitle, victoryReward;
    public Image[] stars;
    public Color starOn = new Color(1f, 0.79f, 0.24f), starOff = new Color(0.79f, 0.82f, 0.88f);
    public Button nextButton, reviveButton, retryButton, resumeButton, pauseRestartButton, soundButton, hapticsButton;
    public TMP_Text soundLabel, hapticsLabel;

    GameManager gm;
    Tween toastTween, vipGlow;

    void Awake()
    {
        gm = FindAnyObjectByType<GameManager>();
        Bind(restartButton, () => gm.RestartLevel());
        Bind(pauseButton, () => gm.SetPaused(true));
        Bind(vipCard.button, () => gm.UseBooster(BoosterType.Vip));
        Bind(sortCard.button, () => gm.UseBooster(BoosterType.Sort));
        Bind(shuffleCard.button, () => gm.UseBooster(BoosterType.Shuffle));
        Bind(nextButton, () => gm.NextLevel());
        Bind(reviveButton, () => gm.Revive());
        Bind(retryButton, () => gm.RestartLevel());
        Bind(resumeButton, () => gm.SetPaused(false));
        Bind(pauseRestartButton, () => gm.RestartLevel());
        Bind(soundButton, () => gm.ToggleSound());
        Bind(hapticsButton, () => gm.ToggleHaptics());

        victoryPanel.SetActive(false);
        losePanel.SetActive(false);
        pausePanel.SetActive(false);
        toastText.alpha = 0f;
        foreach (var card in new[] { vipCard, sortCard, shuffleCard }) card.highlight.gameObject.SetActive(false);
        SetSoundLabel(SoundManager.SoundOn);
        SetHapticsLabel(HapticManager.Enabled);
    }

    // Tall phones give the canvas less than 1080 units of width at Match 0.5: shrink the bar to fit.
    void OnRectTransformDimensionsChange()
    {
        if (boosterBar == null) return;
        float canvasWidth = ((RectTransform)transform).rect.width;
        boosterBar.localScale = Vector3.one * Mathf.Min(1f, (canvasWidth - 40f) / (boosterBar.rect.width + 24f));
    }

    void Start() => OnRectTransformDimensionsChange();

    static void Bind(Button b, Action action)
    {
        b.onClick.AddListener(() =>
        {
            b.transform.DOPunchScale(new Vector3(-0.1f, -0.1f, 0f), 0.22f).SetUnscaled();
            action();
        });
    }

    public void SetLevel(int n) => levelText.text = $"Level {n}";

    public void SetCoins(int coins) => coinText.text = coins.ToString();

    public void SetSoundLabel(bool on) => soundLabel.text = on ? "Sound: On" : "Sound: Off";

    public void SetHapticsLabel(bool on) => hapticsLabel.text = on ? "Haptics: On" : "Haptics: Off";

    public void RefreshBoosters()
    {
        Badge(vipCard, gm.BoosterCount(BoosterType.Vip));
        Badge(sortCard, gm.BoosterCount(BoosterType.Sort));
        Badge(shuffleCard, gm.BoosterCount(BoosterType.Shuffle));
    }

    void Badge(BoosterCard card, int count)
    {
        card.badge.color = count > 0 ? countBadgeColor : plusBadgeColor;
        card.badgeText.text = count > 0 ? count.ToString() : "+";
    }

    public void SetBoosterHighlight(BoosterType b, bool on)
    {
        if (b != BoosterType.Vip) return;
        var glow = vipCard.highlight;
        vipGlow?.Kill();
        glow.gameObject.SetActive(on);
        if (!on) return;
        var t = glow.transform;
        vipGlow = TweenEngine.To(t, 0.7f, e => glow.color = new Color(1f, 0.8f, 0.2f, 0.55f + 0.45f * Mathf.Sin(e * Mathf.PI * 2f)))
            .SetEase(Ease.Linear).SetLoops(-1).SetUnscaled();
    }

    public void ShowToast(string message)
    {
        toastText.text = message;
        toastTween?.Kill();
        toastText.transform.localScale = Vector3.one;
        toastText.transform.DOPunchScale(Vector3.one * 0.12f, 0.3f).SetUnscaled();
        toastTween = TweenEngine.To(toastText.transform, 1.8f, e => toastText.alpha = e < 0.75f ? 1f : 1f - (e - 0.75f) / 0.25f)
            .SetEase(Ease.Linear).SetUnscaled();
    }

    public void ShowVictory(int level, int earnedStars, int reward)
    {
        victoryTitle.text = $"Level {level} Complete!";
        victoryReward.text = $"+{reward} coins";
        Pop(victoryPanel);
        for (int i = 0; i < stars.Length; i++)
        {
            stars[i].color = i < earnedStars ? starOn : starOff;
            stars[i].transform.localScale = Vector3.zero;
            stars[i].transform.DOScale(Vector3.one, 0.35f).SetEase(Ease.OutBack).SetDelay(0.25f + i * 0.15f).SetUnscaled();
        }
        nextButton.transform.DOPunchScale(Vector3.one * 0.08f, 0.9f, 3).SetDelay(0.8f).SetLoops(-1).SetUnscaled();
    }

    public void ShowLose(bool canRevive)
    {
        reviveButton.gameObject.SetActive(canRevive);
        Pop(losePanel);
    }

    public void HideLose() => losePanel.SetActive(false);

    public void ShowPause(bool on)
    {
        if (on) Pop(pausePanel);
        else pausePanel.SetActive(false);
    }

    static void Pop(GameObject panel)
    {
        panel.SetActive(true);
        var card = panel.transform.GetChild(0);
        card.localScale = Vector3.one * 0.6f;
        card.DOScale(Vector3.one, 0.35f).SetEase(Ease.OutBack).SetUnscaled();
    }
}
