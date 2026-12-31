# TheGreeneningOptimizer
The Greenening の動作を軽くするModです。  
画質設定を最低まで落としても重い状態（10〜30 FPS 程度）を改善し、プレイ中やアップグレード／ガーデン画面も含めて全体的に軽くします。  

ゲームの進行やセーブデータには影響ありません。  

# 導入方法
1. [releases](https://github.com/yu-ituki/Mod_TheGreenening/releases) から `TheGreeneningOptimizer_vX.X.X.zip` をダウンロードしてきてください。  
2. zip を展開し、ゲームを終了した状態で **`Apply.bat`** をダブルクリックして実行してください。  
   （初回実行時に元ファイルが `.orig` として自動でバックアップされます）  

# 設定ファイル
適用後、ゲームフォルダ直下に `optimizer.json` が作成されます。  
基本的には初期設定のままで大丈夫ですが、見た目や挙動を変えたい場合はメモ帳などで編集してゲームを再起動してください。

* `Enabled`: Mod全体のオン／オフ
* `DisableVolumetricFog` / `DisableSsao` / `DisableGlow` 等: 重い描画効果のオン／オフ
* `DisableBlurVignette` / `DisableGodRays` / `DisableCookieLight`: フルスクリーン演出・ライトのオン／オフ
* `MaxShadowSize` / `MaxShadowFilter`: シャドウ解像度・フィルタ上限（`0` / `-1` でゲーム標準のまま）
* `FastGroundTextureUpdate` / `GroundTextureUpdateIntervalFrames`: 地面フォグ更新の軽量化・更新間隔
* `FixSilhouetteSpam` / `ThrottleUiUpdates`: シルエット更新・HUD更新の間引き
* `UpgradeScreenUpdateIntervalFrames` / `GardenUiUpdateIntervalFrames`: アップグレード／ガーデン画面の更新間隔
* `MaxHitGroundEffectsPerFrame` / `MaxSmallResourceNumbersPerFrame`: 1フレームあたりの着弾エフェクト・小数値の上限

# 元に戻す方法
* **`Restore.bat`** をダブルクリックすると、バックアップから元の状態に戻ります。  
* もしくは Steam の「ゲームファイルの整合性を確認」でも元に戻せます。  

---

# 技術的な詳細（何をしているか）
このModは `Mono.Cecil` による IL パッチで `The Greenening.dll` にフックを差し込み、ランタイム DLL（`TheGreenening.Optimizer.dll`）を呼び出しています（`The Greenening.deps.json` への登録も自動で行います）。

## 描画（GPU）側
* **最低画質でも切れなかったポストプロセスの無効化**  
  `PostWorld.res` / `PostGarden.res` / `PostUpgrades.res` で `ssao_enabled` や `volumetric_fog_enabled` が有効になっていますが、ゲーム側の `GameSettings.ApplyQualityLevel` が Godot 4 では実行時に反映されない `ProjectSettings.SetSetting` を呼んでいるため、Very Low 設定でも負荷が下がりません。  
  本Modでは `Main._Ready` / シーン切替時 / `ApplyQualityLevel` 後に各シーンの `Environment` を直接書き換えて `VolumetricFog` / `SSAO` / `SSIL` / `SDFGI` / `SSR` を無効化します。
* **白飛び防止のための Glow 無効化**  
  `VolumetricFog` を切るとフォグ減衰がなくなり、`Glow`（Bloom）が強く反応してドームの顔などが白飛びするため、`GlowEnabled` も併せて無効化しています（`Main.SwitchToSequence` 等で非同期に再有効化される挙動も抑えています）。
* **フルスクリーン `hint_screen_texture` シェーダー等の無効化**  
  画面全体のミップマップ生成を伴う `BlurVignette` や `GodRays`、`CookieLight` を無効化しています（シーン切替時に `ColorRect` が再表示されて白画面にならないよう透明化も実施）。
* **シャドウ・AA の上限調整**  
  `TAA` / `MSAA` を抑え、シャドウ解像度・フィルタはシャドウアクネ（モアレ）が出ない `2048` / `SoftLow` を上限としています。

## 処理（CPU）側
* **地面フォグの `SetPixel` 一括化（`GroundRenderer`）**  
  元処理では `FogState.CheckStateChanges()` が変化ピクセル1個ごとに `renderImage.SetPixel(x, y, color)`（C# → Godot C++ のネイティブ呼び出し）を1フレームに数千〜数万回呼んでいました。  
  本Modでは C# 側の `byte[]` バッファへ直接 RGBA8 値を書き込み、更新タイミングで `Image.SetData` → `ImageTexture.Update` を1回だけ呼ぶ形に置き換えています（更新間隔も2フレームごとに間引き）。
* **シルエット更新の過剰呼び出し抑制（`DiscoManager.UpdateSilhouettes`）**  
  水滴が1滴当たるたびに未発見オブジェクト全件へ同じテクスチャを再設定していた処理を、1フレーム最大1回に制限しています。
* **UI・エフェクトのスパイク抑制（`IngameUI` / `WaterEffects` / `ResourceNumbers`）**  
  同一フレーム内の `IngameUI.UpdateUI()` 多重呼び出しを Dirty フラグで間引き、着弾パーティクルと小数値（Small のみ）の1フレームあたり同時生成数に上限を設けています。
* **アップグレード／ガーデン画面の毎フレーム更新間引き（`UpgradeScreen` / `Garden`）**  
  毎フレーム全アップグレード要素の `UpdateState()` やガーデン UI 更新を回していた処理を数フレームおきに間引いています（購入時・シーン切替直後は即時反映）。
* **その他マイクロ最適化**  
  * `FogState.GetUV` の毎滴 `GlobalTransform.AffineInverse()` 計算を、事前キャッシュ済みの `groundRenderer.groundInverse` 参照に置換
  * `ObjectPool<T>.Return` の `Contains` + `Remove`（O(N) 走査＋配列シフト）を末尾スワップ削除（O(1)）に置換
