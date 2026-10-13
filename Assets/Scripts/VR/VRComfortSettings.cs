using UnityEngine;

/// <summary>
/// VR の視点回転の設定（右スティック左右で向きを変えるときの動き方）。
/// タイトル画面で切り替え、PlayerPrefs に保存して次回の起動でも使う。
/// </summary>
public static class VRComfortSettings
{
    public enum TurnStyle
    {
        /// <summary>倒すたびに一定の角度ずつ向きを変える（酔いにくい）。</summary>
        Snap,
        /// <summary>倒している間、倒した量に応じて滑らかに向きを変える。</summary>
        Smooth
    }

    public const float SnapTurnAngle = 45f;
    // 滑らかに回るときの、スティックを倒し切ったときの速さ（度/秒）。
    public const float SmoothTurnSpeed = 60f;

    const string TurnStyleKey = "VR.TurnStyle";
    const float SnapTurnPressThreshold = 0.75f;
    const float SnapTurnReleaseThreshold = 0.35f;
    const float SmoothTurnDeadZone = 0.2f;

    static bool loaded;
    static TurnStyle turnStyle;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        loaded = false;
    }

    public static TurnStyle Turn
    {
        get
        {
            if (!loaded)
            {
                loaded = true;
                turnStyle = PlayerPrefs.GetInt(TurnStyleKey, (int)TurnStyle.Snap) == (int)TurnStyle.Smooth
                    ? TurnStyle.Smooth
                    : TurnStyle.Snap;
            }

            return turnStyle;
        }
        set
        {
            loaded = true;
            turnStyle = value;
            PlayerPrefs.SetInt(TurnStyleKey, (int)value);
            PlayerPrefs.Save();
        }
    }

    /// <summary>
    /// 右スティックの左右の入力から、このフレームに回る角度（度、右回りが正）を求める。
    /// 段階式は倒したときに一度だけ SnapTurnAngle 回り、スティックを戻すまで次は回らない。
    /// 滑らかは倒している間、倒した量に応じて回り続ける。
    /// </summary>
    /// <param name="snapLatched">段階式で、倒したまま戻していない状態を覚えておく変数。</param>
    public static float GetTurnAngle(float stickX, ref bool snapLatched, float deltaTime)
    {
        float magnitude = Mathf.Abs(stickX);
        if (Turn == TurnStyle.Smooth)
        {
            snapLatched = false;
            if (magnitude < SmoothTurnDeadZone)
            {
                return 0f;
            }

            float strength = Mathf.InverseLerp(SmoothTurnDeadZone, 1f, magnitude);
            return Mathf.Sign(stickX) * strength * SmoothTurnSpeed * deltaTime;
        }

        if (snapLatched)
        {
            if (magnitude < SnapTurnReleaseThreshold)
            {
                snapLatched = false;
            }

            return 0f;
        }

        if (magnitude < SnapTurnPressThreshold)
        {
            return 0f;
        }

        snapLatched = true;
        return Mathf.Sign(stickX) * SnapTurnAngle;
    }
}
