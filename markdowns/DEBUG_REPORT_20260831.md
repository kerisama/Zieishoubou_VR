# デバッグレポート 2026-08-31

## 実装できている主な機能

- タイトル画面から訓練モード、偵察モード、シナリオ作成モードへ遷移できる。
- 訓練モードで通報係、消火係、避難誘導係を選択できる。
- シングルプレイとLANマルチプレイの入口がある。
- シナリオ作成モードで客、従業員、プレイヤー、炎、消火器、電話機を配置できる。
- シナリオ作成モードで炎の延焼設定を保存できる。延焼あり、延焼なし、延焼間隔の設定に対応している。
- 通報係は火災確認、他従業員への状況共有、119番通報、客への火災周知を行える。
- 消火係は火災情報の受信、消火器取得、安全ピン・ホース操作、放射、消火成功/失敗報告を行える。
- 消火係が安全ピンを抜いた後に「消火器：使用可能です」をToDoに表示できる。
- 消火係が消火不能または消火失敗になった場合、次フェイズへ進める。
- 消火係が火災報告後に「避難誘導を開始してください」を表示できる。
- 避難誘導係は通報係・消火係から受け取った火災位置、使用不可出口、消火成否をToDoへ反映できる。
- 避難誘導係は客への移動指示、誘導、避難完了、逃げ遅れ確認を評価できる。
- 火災と煙の拡大、延焼速度、延焼停止設定がある。
- 採点基準に沿って、通報、消火、避難誘導の主要行動を評価できる。
- LANマルチプレイでは部屋作成、参加、役割の重複拒否、役割選択、ゲーム開始同期、プレイヤー同期の仕組みがある。

## 今回実行したデバッグ

- EditModeテスト: 28件中28件成功。
- PlayModeテスト: 14件中14件成功。
- Windowsビルド: `VRTrainingFullValidation.exe` の生成に成功。
- シナリオ作成モードのスタンドアロン自動デバッグ: PASS。
- `git diff --check`: 空白エラーなし。
- LAN 3人同期スタンドアロン自動デバッグ: 未完全PASS。

## 検出して修正した不具合

- LAN消火器取得APIが消火器ルートオブジェクトしか受け付けず、子オブジェクトを渡すと取得リクエストに失敗していた。
- `GameMultiplayerController.TryRequestExtinguisherPickup` と `TryRequestExtinguisherDrop` で、消火器の子・親・登録済みオブジェクト関係からIDを解決するようにした。
- LAN自動デバッグ側の消火器探索が非アクティブなテンプレートやUI要素を拾う可能性があったため、探索条件を実シーンの配置物に寄せた。
- Gameシーン上の消火器 prefab が訓練エリア外の極端に遠い座標に置かれていたため、プレイヤー初期位置付近へ移動した。

## 残っている課題

- LAN 3人同期のスタンドアロン自動デバッグは、ロビー参加、3人メンバー認識、役割選択、ゲーム開始までは通る。
- 現時点のLAN自動デバッグは、ゲーム開始後のリモートプレイヤー位置収束判定でFAILしている。
- 直近のFAIL内容は、リモートプレイヤーの実座標が初期位置のままになり、期待座標へ収束しないというもの。
- そのため、LANの「ゲーム内の移動同期、消火器取得同期、火災状態同期、退出同期、タイトル復帰」までは完全PASS確認できていない。

## ログ

- EditMode: `Logs/FullValidationEditModeAfterFix_20260831.xml`
- PlayMode: `Logs/FullValidationPlayModeAfterFix_20260831.xml`
- Windowsビルド: `Logs/FullValidationBuildAfterExtinguisherPlacementFix_20260831.log`
- シナリオ作成モード: `Logs/FullValidationScenarioSmoke_20260831.log`
- LAN最新Host: `Logs/FullValidationLanPlacementFixedHost_20260831.log`
- LAN最新Fireman: `Logs/FullValidationLanPlacementFixedFireman_20260831.log`
- LAN最新Escort: `Logs/FullValidationLanPlacementFixedEscort_20260831.log`

## 注意

- `-nographics` 実行ではURPやTextMeshProの shader unsupported が多数出る。今回の機能判定では、C#コンパイルエラーやテスト失敗とは分けて扱った。
- VR実機、実際の複数PC LAN、音声、視覚演出の見た目品質は今回の自動デバッグだけでは保証できない。
