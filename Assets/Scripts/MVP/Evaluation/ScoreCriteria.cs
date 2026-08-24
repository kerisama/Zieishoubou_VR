using UnityEngine;

namespace VRTraining.MVP
{
    [CreateAssetMenu(
        fileName = "S01ScoreCriteria",
        menuName = "VR Training MVP/Score Criteria")]
    public sealed class ScoreCriteria : ScriptableObject
    {
        [Header("Category weights")]
        [SerializeField, Tooltip("行動正確性の総合スコアへの重み")]
        float accuracyWeight = 0.35f;
        [SerializeField, Tooltip("情報連携の総合スコアへの重み")]
        float coordinationWeight = 0.25f;
        [SerializeField, Tooltip("安全性の総合スコアへの重み")]
        float safetyWeight = 0.25f;
        [SerializeField, Tooltip("対応時間の総合スコアへの重み")]
        float timeWeight = 0.15f;

        [Header("Safety gate")]
        [SerializeField, Tooltip("この値未満の安全性に安全ゲートを適用する")]
        float safetyGateThreshold = 60f;
        [SerializeField, Tooltip("安全ゲート適用時の総合スコア上限")]
        float safetyGateOverallCap = 59f;
        [SerializeField, Tooltip("S-01 の安全性満点")]
        float safetyMaximum = 8f;

        [Header("Response time thresholds")]
        [SerializeField, Tooltip("100点となる所要時間上限（秒）")]
        float time100Seconds = 180f;
        [SerializeField, Tooltip("88点となる所要時間上限（秒）")]
        float time88Seconds = 240f;
        [SerializeField, Tooltip("75点となる所要時間上限（秒）")]
        float time75Seconds = 300f;
        [SerializeField, Tooltip("60点となる所要時間上限（秒）")]
        float time60Seconds = 420f;

        [Header("Coordination delays")]
        [SerializeField] float inspectionReportTarget = 15f;
        [SerializeField] float inspectionReportMaximum = 60f;
        [SerializeField] float broadcastTarget = 30f;
        [SerializeField] float broadcastMaximum = 90f;
        [SerializeField] float abortReportTarget = 10f;
        [SerializeField] float abortReportMaximum = 45f;
        [SerializeField, Tooltip("相互待ち時間が0点となる上限（秒）")]
        float waitMaximum = 180f;

        public float AccuracyWeight => accuracyWeight;
        public float CoordinationWeight => coordinationWeight;
        public float SafetyWeight => safetyWeight;
        public float TimeWeight => timeWeight;
        public float SafetyGateThreshold => safetyGateThreshold;
        public float SafetyGateOverallCap => safetyGateOverallCap;
        public float SafetyMaximum => Mathf.Max(0.001f, safetyMaximum);
        public float Time100Seconds => time100Seconds;
        public float Time88Seconds => time88Seconds;
        public float Time75Seconds => time75Seconds;
        public float Time60Seconds => time60Seconds;
        public float InspectionReportTarget => inspectionReportTarget;
        public float InspectionReportMaximum => inspectionReportMaximum;
        public float BroadcastTarget => broadcastTarget;
        public float BroadcastMaximum => broadcastMaximum;
        public float AbortReportTarget => abortReportTarget;
        public float AbortReportMaximum => abortReportMaximum;
        public float WaitMaximum => Mathf.Max(0.001f, waitMaximum);

        public bool HasValidWeights =>
            Mathf.Approximately(
                accuracyWeight + coordinationWeight + safetyWeight + timeWeight,
                1f);

        void OnValidate()
        {
            accuracyWeight = Mathf.Max(0f, accuracyWeight);
            coordinationWeight = Mathf.Max(0f, coordinationWeight);
            safetyWeight = Mathf.Max(0f, safetyWeight);
            timeWeight = Mathf.Max(0f, timeWeight);
            safetyGateThreshold = Mathf.Clamp(safetyGateThreshold, 0f, 100f);
            safetyGateOverallCap = Mathf.Clamp(safetyGateOverallCap, 0f, 100f);
            safetyMaximum = Mathf.Max(0.001f, safetyMaximum);
            waitMaximum = Mathf.Max(0.001f, waitMaximum);
        }
    }

    public readonly struct ScoreCriteriaSnapshot
    {
        public readonly float AccuracyWeight;
        public readonly float CoordinationWeight;
        public readonly float SafetyWeight;
        public readonly float TimeWeight;
        public readonly float SafetyGateThreshold;
        public readonly float SafetyGateOverallCap;
        public readonly float SafetyMaximum;
        public readonly float Time100Seconds;
        public readonly float Time88Seconds;
        public readonly float Time75Seconds;
        public readonly float Time60Seconds;
        public readonly float InspectionReportTarget;
        public readonly float InspectionReportMaximum;
        public readonly float BroadcastTarget;
        public readonly float BroadcastMaximum;
        public readonly float AbortReportTarget;
        public readonly float AbortReportMaximum;
        public readonly float WaitMaximum;

        public ScoreCriteriaSnapshot(ScoreCriteria asset)
        {
            if (asset == null)
            {
                AccuracyWeight = 0.35f;
                CoordinationWeight = 0.25f;
                SafetyWeight = 0.25f;
                TimeWeight = 0.15f;
                SafetyGateThreshold = 60f;
                SafetyGateOverallCap = 59f;
                SafetyMaximum = 8f;
                Time100Seconds = 180f;
                Time88Seconds = 240f;
                Time75Seconds = 300f;
                Time60Seconds = 420f;
                InspectionReportTarget = 15f;
                InspectionReportMaximum = 60f;
                BroadcastTarget = 30f;
                BroadcastMaximum = 90f;
                AbortReportTarget = 10f;
                AbortReportMaximum = 45f;
                WaitMaximum = 180f;
                return;
            }

            AccuracyWeight = asset.AccuracyWeight;
            CoordinationWeight = asset.CoordinationWeight;
            SafetyWeight = asset.SafetyWeight;
            TimeWeight = asset.TimeWeight;
            SafetyGateThreshold = asset.SafetyGateThreshold;
            SafetyGateOverallCap = asset.SafetyGateOverallCap;
            SafetyMaximum = asset.SafetyMaximum;
            Time100Seconds = asset.Time100Seconds;
            Time88Seconds = asset.Time88Seconds;
            Time75Seconds = asset.Time75Seconds;
            Time60Seconds = asset.Time60Seconds;
            InspectionReportTarget = asset.InspectionReportTarget;
            InspectionReportMaximum = asset.InspectionReportMaximum;
            BroadcastTarget = asset.BroadcastTarget;
            BroadcastMaximum = asset.BroadcastMaximum;
            AbortReportTarget = asset.AbortReportTarget;
            AbortReportMaximum = asset.AbortReportMaximum;
            WaitMaximum = asset.WaitMaximum;
        }
    }
}
