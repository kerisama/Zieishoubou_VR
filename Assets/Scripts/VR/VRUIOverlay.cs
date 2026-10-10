using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// VR 用の UI パネルを、棚や壁より手前に常に描画するためのマテリアル差し替え。
/// スーパーの通路では 1～2m 先のパネルが棚にめり込んで隠れやすいので、深度テストを行わない
/// シェーダー（XRI の UI/NoZTest と TextMeshPro の Overlay 版）に切り替える。
/// </summary>
public static class VRUIOverlay
{
    // シェーダーをビルドに含めるため、各シェーダーを使うマテリアルを Resources に置いている。
    const string UIMaterialPath = "VRUI/VRUIOverlay";
    const string TextMaterialPath = "VRUI/VRTextOverlay";
    const string MobileTextMaterialPath = "VRUI/VRTextMobileOverlay";

    /// <summary>VR の UI を他の半透明物（煙や炎）より後に描くための並び順。</summary>
    public const int SortingOrder = 30000;

    static readonly Dictionary<Material, Material> textOverlayMaterials = new Dictionary<Material, Material>();
    static readonly List<Graphic> graphics = new List<Graphic>();
    static Material uiOverlayMaterial;
    static Shader textOverlayShader;
    static Shader mobileTextOverlayShader;
    static bool loaded;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        textOverlayMaterials.Clear();
        uiOverlayMaterial = null;
        textOverlayShader = null;
        mobileTextOverlayShader = null;
        loaded = false;
    }

    /// <summary>root 以下の UI を最前面描画にする。新しく追加された UI にも適用できるよう、何度呼んでもよい。</summary>
    public static void Apply(Transform root)
    {
        if (root == null || !LoadMaterials())
        {
            return;
        }

        root.GetComponentsInChildren(true, graphics);
        foreach (Graphic graphic in graphics)
        {
            if (graphic is TMP_Text text)
            {
                ApplyToText(text);
            }
            else if (!(graphic is TMP_SubMeshUI) && graphic.material == graphic.defaultMaterial)
            {
                // 独自マテリアルを使っている UI は見た目が変わらないようそのままにする。
                graphic.material = uiOverlayMaterial;
            }
        }

        graphics.Clear();
    }

    static void ApplyToText(TMP_Text text)
    {
        Material source = text.fontSharedMaterial;
        if (source == null || source.shader == textOverlayShader || source.shader == mobileTextOverlayShader)
        {
            return;
        }

        if (!textOverlayMaterials.TryGetValue(source, out Material overlay) || overlay == null)
        {
            bool mobile = source.shader != null && source.shader.name.Contains("Mobile");
            Shader shader = mobile && mobileTextOverlayShader != null ? mobileTextOverlayShader : textOverlayShader;
            if (shader == null)
            {
                return;
            }

            overlay = new Material(source) { name = source.name + " (VR Overlay)", shader = shader };
            textOverlayMaterials[source] = overlay;
        }

        text.fontSharedMaterial = overlay;
    }

    static bool LoadMaterials()
    {
        if (loaded)
        {
            return uiOverlayMaterial != null && textOverlayShader != null;
        }

        loaded = true;
        uiOverlayMaterial = Resources.Load<Material>(UIMaterialPath);
        textOverlayShader = Resources.Load<Material>(TextMaterialPath)?.shader;
        mobileTextOverlayShader = Resources.Load<Material>(MobileTextMaterialPath)?.shader;
        if (uiOverlayMaterial == null || textOverlayShader == null)
        {
            Debug.LogWarning("[VR] 最前面描画用のマテリアル（Resources/VRUI）が見つかりません。UI が棚などに隠れることがあります。");
            return false;
        }

        return true;
    }
}
