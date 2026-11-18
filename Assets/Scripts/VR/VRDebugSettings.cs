using UnityEngine;

/// <summary>
/// VR のデバッグ用の表示の設定。タイトル画面で切り替え、PlayerPrefs に保存して次回の起動でも使う。
/// </summary>
public static class VRDebugSettings
{
    const string ShowFrameRateKey = "VR.Debug.ShowFrameRate";

    static bool loaded;
    static bool showFrameRate;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        loaded = false;
    }

    /// <summary>左手のパネルに現在のフレームレートを表示するなら true。既定はオフ。</summary>
    public static bool ShowFrameRate
    {
        get
        {
            if (!loaded)
            {
                loaded = true;
                showFrameRate = PlayerPrefs.GetInt(ShowFrameRateKey, 0) != 0;
            }

            return showFrameRate;
        }
        set
        {
            loaded = true;
            showFrameRate = value;
            PlayerPrefs.SetInt(ShowFrameRateKey, value ? 1 : 0);
            PlayerPrefs.Save();
        }
    }
}
