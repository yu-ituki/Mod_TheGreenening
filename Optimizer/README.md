# TheGreeneningOptimizer
The Greenening の動作を軽くするModです。  
画質設定を最低まで落としても 10〜30 FPS くらいしか出ない状態を改善し、プレイ中やアップグレード／ガーデン画面も含めて全体的に軽くします。  

ゲームの進行やセーブデータには影響ありません。  

# 導入方法
1. [releases](https://github.com/yu-ituki/Mod_TheGreenening/releases/tag/v1.0.0) から `TheGreeneningOptimizer_v1.0.0.zip` をダウンロードしてきてください。
2. zip を展開し、ゲームを終了した状態で `Apply.bat` を実行してください。  
   初回実行時に元ファイルが `.orig` として自動でバックアップされます。

# 設定ファイル
適用後、ゲームフォルダ直下に `optimizer.json` が作られます。  
基本的には初期設定のままで大丈夫ですが、見た目や挙動を変えたい場合はメモ帳などで編集してゲームを再起動してください。

* `Enabled`：Mod全体のオン／オフ
* `DisableVolumetricFog` / `DisableSsao` / `DisableGlow` など：重い描画効果のオン／オフ
* `DisableBlurVignette` / `DisableGodRays` / `DisableCookieLight`：画面全体の演出やライトのオン／オフ
* `MaxShadowSize` / `MaxShadowFilter`：シャドウの解像度とフィルタ上限（`0` / `-1` にするとゲーム標準のまま）
* `FastGroundTextureUpdate` / `GroundTextureUpdateIntervalFrames`：地面フォグ更新の軽量化と更新間隔
* `FixSilhouetteSpam` / `ThrottleUiUpdates`：シルエット更新とHUD更新の間引き
* `UpgradeScreenUpdateIntervalFrames` / `GardenUiUpdateIntervalFrames`：アップグレード／ガーデン画面の更新間隔
* `MaxHitGroundEffectsPerFrame` / `MaxSmallResourceNumbersPerFrame`：1フレームあたりの着弾エフェクトと小さい数値の上限

# 元に戻す方法
* `Restore.bat` を実行するとバックアップから元の状態に戻ります。
* もしくは Steam の「ゲームファイルの整合性を確認」でも元に戻せます。

---

# 技術的な話（中身で何をしているか）

`Mono.Cecil` で `The Greenening.dll` に IL パッチを当てて、ランタイム DLL（`TheGreenening.Optimizer.dll`）を呼ぶ形にしています。`The Greenening.deps.json` への登録もパッチャー側で自動で行います。

## 描画まわり（GPU）

### 最低画質にしても切れていなかったポストプロセスを切る
`PostWorld.res` / `PostGarden.res` / `PostUpgrades.res` で `ssao_enabled` や `volumetric_fog_enabled` が有効になっていますが、ゲーム側の `GameSettings.ApplyQualityLevel` が Godot 4 では実行中に反映されない `ProjectSettings.SetSetting` を呼んでいるため、画質を最低にしても負荷が下がりませんでした。  
シーン読み込み時や画質適用後に各シーンの `Environment` を直接書き換えて、`VolumetricFog` / `SSAO` / `SSIL` / `SDFGI` / `SSR` を切っています。

### 白飛び防止で Glow も切る
`VolumetricFog` を切るとフォグによる暗さがなくなって `Glow`（Bloom）が強く反応し、ドームの顔などが白飛びしてしまうため `GlowEnabled` も切っています。シーン切替時（`Main.SwitchToSequence` 等）に非同期で戻される分も抑えています。

### フルスクリーン演出とシャドウの調整
画面全体のミップマップ生成が走る `BlurVignette` と、`GodRays` / `CookieLight` を無効にしています。シーン切替時に `ColorRect` が再表示されて白画面にならないよう、色も透明にしています。  
あわせて `TAA` / `MSAA` を抑え、シャドウはモアレ（シャドウアクネ）が出ない `2048` / `SoftLow` を上限にしています。

## 処理まわり（CPU）

### 地面フォグの SetPixel を一括転送に変更（GroundRenderer）
元の処理では `FogState.CheckStateChanges()` が変化したピクセル1個ごとに `renderImage.SetPixel(x, y, color)` を呼んでおり、1フレームに数千〜数万回のネイティブ呼び出しが発生していました。  
C# 側の `byte[]` バッファに RGBA8 値をまとめて書いて、更新タイミングで `Image.SetData` → `ImageTexture.Update` を1回だけ呼ぶように変えています（更新も2フレームおきに間引き）。

### シルエット更新の連打を抑制（DiscoManager.UpdateSilhouettes）
水滴が1滴当たるたびに未発見オブジェクト全件へ同じテクスチャを再設定していたので、1フレーム最大1回までにしています。

### UI・エフェクトの間引き（IngameUI / WaterEffects / ResourceNumbers）
同じフレーム内で何度も呼ばれる `IngameUI.UpdateUI()` をまとめて更新するようにし、着弾パーティクルと小さい数値（Small のみ）の1フレームあたりの生成数に上限を入れています。

### アップグレード／ガーデン画面の毎フレーム更新を間引き（UpgradeScreen / Garden）
放置中でも毎フレーム全アップグレード要素の `UpdateState()` やガーデン UI 更新が走っていたため、数フレームおきに間引いています。購入時や画面を開いた直後はそのまま即時反映されます。

### その他
* `FogState.GetUV` が水滴ごとに `GlobalTransform.AffineInverse()` を計算していたのを、キャッシュ済みの `groundRenderer.groundInverse` を見るように変更
* `ObjectPool<T>.Return` の `Contains` + `Remove` を末尾スワップ削除に変更
