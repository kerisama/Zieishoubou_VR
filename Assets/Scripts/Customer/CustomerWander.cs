using UnityEngine;

/// <summary>
/// 現行の客エージェント用コンポーネント。
/// CustomerAgentMove の属性・知識・探索・炎回避・追従・避難機能と、
/// 現行プロジェクトの Exit タグ、従業員／プレイヤー指示APIを統合している。
/// </summary>
[AddComponentMenu("Agents/Customer Wander (Merged)")]
public class CustomerWander : CustomerAgentMove
{
    // 旧 CustomerMoveAction とのソース互換用。
    public void NotifyExternalDestinationSet()
    {
    }

    public void SetExternalControl(bool controlled)
    {
        enabled = !controlled;
    }
}
