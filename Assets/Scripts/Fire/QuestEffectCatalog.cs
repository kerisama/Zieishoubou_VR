using UnityEngine;

[CreateAssetMenu(menuName = "VR Training/Quest Effect Catalog")]
public sealed class QuestEffectCatalog : ScriptableObject
{
    const string ResourceName = "QuestEffectCatalog";
    static QuestEffectCatalog instance;

    public GameObject smokePrefab;
    public GameObject groundFogPrefab;
    public Material fireMaterial;
    public Material smokeMaterial;
    public Material groundFogMaterial;

    public static QuestEffectCatalog Load()
    {
        if (instance == null)
        {
            instance = Resources.Load<QuestEffectCatalog>(ResourceName);
        }
        return instance;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void PreloadOnQuest()
    {
        if (Application.platform == RuntimePlatform.Android)
        {
            Load();
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
    }
}
